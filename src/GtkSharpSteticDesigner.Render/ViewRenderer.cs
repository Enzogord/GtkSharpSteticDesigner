using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Render
{
	/// <summary>Builds a view from live GTK# controls in an invisible window and takes a picture of it.</summary>
	public sealed partial class ViewRenderer
	{
		private const int MaxDepth = 12;
		private const int MaxSize = ViewEditor.MaxDesignSize;

		private static readonly HashSet<string> skipped = new HashSet<string> {
			"MemberName", "Visible", "HasDefault", "MnemonicWidget", "Group", "Type", "Icon", "StockId", "ResponseId", "AutoSize", "type",
			"Tooltip", "Events", "ExtensionEvents", "IsTextCombo", "Items", "NRows", "NColumns"
		};

		[DllImport("libgtk-win32-2.0-0.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern IntPtr gtk_offscreen_window_new();

		[DllImport("libgtk-win32-2.0-0.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern IntPtr gtk_offscreen_window_get_pixbuf(IntPtr window);

		/// <summary>
		/// The picture of an offscreen window, null if there is none. GTK gives it with a reference that has to be released:
		/// new Gdk.Pixbuf(handle) would take one more and the pixels would never be freed.
		/// </summary>
		private static Gdk.Pixbuf TakePicture(Gtk.Window window)
		{
			var handle = gtk_offscreen_window_get_pixbuf(window.Handle);
			return handle == IntPtr.Zero ? null : (Gdk.Pixbuf)GLib.Object.GetObject(handle, true);
		}

		private readonly ControlLibrary library;
		private List<string> problems;
		private List<KeyValuePair<string, Gtk.Widget>> elements;
		private List<Gtk.Widget> hidden;
		private Dictionary<string, Gtk.RadioButton> radioGroups;
		private Dictionary<Gtk.Widget, Gtk.Widget> tabPages;
		private Gtk.UIManager uiManager;
		private readonly Dictionary<KeyValuePair<string, Gtk.IconSize>, Gdk.Pixbuf> stockIcons = new Dictionary<KeyValuePair<string, Gtk.IconSize>, Gdk.Pixbuf>();
		private bool iconsAdded, showEmpty;
		private IReadOnlyDictionary<string, string> changedViews;

		public ViewRenderer(ControlLibrary library)
		{
			this.library = library;
			GLib.ExceptionManager.UnhandledException += e => {
				e.ExitApplication = false;
				problems?.Add("Error inside a control: " + ((Exception)e.ExceptionObject).GetBaseException().Message);
			};
		}

		public SteticDocument Document { get; set; }

		public RenderResult Render(RenderRequest request)
		{
			Reset(request);
			var view = request.Markup.Length > 0 ? Parse(request.Markup) : Document.FindView(request.View)?.Element;
			if(view == null)
				return new RenderResult { Error = "gui.stetic has no view " + request.View };

			var window = new Gtk.Window(gtk_offscreen_window_new());
			try {
				var root = CreateRoot(view, 0);
				window.Add(root);
				window.ShowAll();
				if(!request.ShowHidden)
					foreach(var widget in hidden)
						widget.Hide();
				Reveal(request.Reveal);
				var design = view.GetAttribute("design-size").Split(' ');
				var natural = root.SizeRequest();
				int width = Size(natural.Width, design, 0), height = Size(natural.Height, design, 1);
				window.SetDefaultSize(width, height);
				window.QueueResize();
				Pump();
				if(ScrollTo(request.Reveal))
					Pump();
				using(var picture = TakePicture(window)) {
					if(picture == null)
						return new RenderResult { Error = "GTK did not return a picture", Problems = problems };
					var bounds = elements.Select(e => Bounds(e.Key, e.Value, window)).Where(b => b.Width > 0).ToList();
					using(var shown = OpenMenus(view, request.Reveal, picture, bounds)) {
						var image = shown ?? picture;
						return new RenderResult {
							Png = image.SaveToBuffer("png"), Width = picture.Width, Height = picture.Height, ImageWidth = image.Width, ImageHeight = image.Height,
							MinWidth = natural.Width, MinHeight = natural.Height, Elements = bounds, Problems = problems.Distinct().ToList()
						};
					}
				}
			} finally {
				window.Destroy();
				Pump();
			}
		}

		/// <summary>Property values of a newly created control.</summary>
		public RenderResult Describe(string name)
		{
			var result = new RenderResult();
			problems = new List<string>();
			var type = library.Find(name);
			if(type == null || library.IsOwn(type) || type.IsAbstract || !typeof(Gtk.Widget).IsAssignableFrom(type) || typeof(Gtk.Window).IsAssignableFrom(type))
				return result;
			Gtk.Widget widget;
			try {
				widget = Instantiate(Parse("<widget class=\"" + name + "\" id=\"x\" />"), type);
			} catch(Exception) {
				return result;
			}
			foreach(var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetSetMethod() != null && p.GetIndexParameters().Length == 0)) {
				var kind = property.PropertyType;
				if(result.Defaults.ContainsKey(property.Name) || !kind.IsEnum && !kind.IsPrimitive && kind != typeof(string) && kind != typeof(decimal))
					continue;
				try {
					result.Defaults[property.Name] = System.Convert.ToString(property.GetValue(widget, null), CultureInfo.InvariantCulture) ?? "";
				} catch(Exception) {
					// The value is not available until the control is set up
				}
			}
			widget.Destroy();
			return result;
		}

		public RenderResult StockIcons(string size)
		{
			var result = new RenderResult();
			problems = result.Problems;
			AddProjectIcons();
			var pixels = (Gtk.IconSize)Enum.Parse(typeof(Gtk.IconSize), size);
			foreach(var id in Gtk.Stock.ListIds().Distinct()) {
				var icon = Gtk.IconFactory.LookupDefault(id) == null ? null : StockIcon(id, pixels);
				if(icon != null)
					result.Icons[id] = icon.SaveToBuffer("png");
			}
			return result;
		}

		/// <summary>GTK never frees the pixels of an icon it has rendered, so every icon is rendered once. Null if there is no such icon.</summary>
		private Gdk.Pixbuf StockIcon(string id, Gtk.IconSize size)
		{
			var key = new KeyValuePair<string, Gtk.IconSize>(id, size);
			if(stockIcons.TryGetValue(key, out var icon))
				return icon;
			using(var holder = new Gtk.Invisible()) {
				icon = holder.RenderIcon(id, size, null);
				holder.Destroy();
			}
			if(icon != null)
				stockIcons.Add(key, icon);
			return icon;
		}

		private void Reset(RenderRequest request)
		{
			problems = new List<string>(library.Problems);
			elements = new List<KeyValuePair<string, Gtk.Widget>>();
			hidden = new List<Gtk.Widget>();
			radioGroups = new Dictionary<string, Gtk.RadioButton>();
			tabPages = new Dictionary<Gtk.Widget, Gtk.Widget>();
			uiManager = null;
			showEmpty = request.ShowEmpty;
			changedViews = request.ChangedViews;
			AddProjectIcons();
		}

		private static XmlElement Parse(string markup)
		{
			var document = new XmlDocument { PreserveWhitespace = true };
			document.LoadXml(markup);
			return document.DocumentElement;
		}

		private static int Size(int natural, string[] design, int index)
		{
			int wanted = design.Length == 2 && int.TryParse(design[index], out var value) ? value : 0;
			return Math.Min(MaxSize, Math.Max(1, Math.Max(natural, wanted)));
		}

		private static void Pump()
		{
			// Animations and timers can keep adding events forever
			for(int i = 0; i < 2000 && Gtk.Application.EventsPending(); i++)
				Gtk.Application.RunIteration(false);
		}

		private static ElementBounds Bounds(string id, Gtk.Widget widget, Gtk.Widget window)
		{
			if(!widget.IsMapped || !widget.TranslateCoordinates(window, 0, 0, out int x, out int y))
				return default;
			var visible = new Gdk.Rectangle(x, y, widget.Allocation.Width, widget.Allocation.Height);
			// Scrolled contents are only partly visible, the rest must not catch clicks
			for(var parent = widget.Parent; parent != null; parent = parent.Parent) {
				if(parent is Gtk.ScrolledWindow && parent.TranslateCoordinates(window, 0, 0, out int left, out int top))
					visible = Gdk.Rectangle.Intersect(visible, new Gdk.Rectangle(left, top, parent.Allocation.Width, parent.Allocation.Height));
			}
			if(visible.Width <= 0 || visible.Height <= 0)
				return default;
			return new ElementBounds { Id = id, X = visible.X, Y = visible.Y, Width = visible.Width, Height = visible.Height };
		}

		private bool ScrollTo(string id)
		{
			var target = elements.FirstOrDefault(e => e.Key == id).Value;
			bool scrolled = false;
			for(var parent = target?.Parent; parent != null; parent = parent.Parent) {
				if(!(parent is Gtk.ScrolledWindow window) || !(window.Child is Gtk.Viewport viewport) || !target.TranslateCoordinates(viewport.Child, 0, 0, out int x, out int y))
					continue;
				window.Hadjustment.ClampPage(x, x + target.Allocation.Width);
				window.Vadjustment.ClampPage(y, y + target.Allocation.Height);
				scrolled = true;
			}
			return scrolled;
		}

		private void Reveal(string id)
		{
			var target = elements.FirstOrDefault(e => e.Key == id).Value;
			for(var widget = target; widget != null; widget = widget.Parent) {
				if(widget is Gtk.Expander expander && widget != target)
					expander.Expanded = true;
				if(tabPages.TryGetValue(widget, out var page) && page.Parent is Gtk.Notebook tabs)
					tabs.CurrentPage = tabs.PageNum(page);
				else if(widget.Parent is Gtk.Notebook notebook && notebook.PageNum(widget) >= 0)
					notebook.CurrentPage = notebook.PageNum(widget);
			}
		}

		#region Open menus

		/// <summary>
		/// Draws the menus on the way to the selected item over the picture, like the designer of MonoDevelop: the popups of GTK cannot be a part of
		/// a picture, so each is a vertical menu bar in a frame. Adds the places of their items to the bounds. Null if no menu is open.
		/// </summary>
		private Gdk.Pixbuf OpenMenus(XmlElement view, string selected, Gdk.Pixbuf picture, List<ElementBounds> bounds)
		{
			if(!BarItem.IsItem(selected))
				return null;
			string barId = BarItem.BarOf(selected);
			var bar = view.SelectNodes("descendant::widget").OfType<XmlElement>().FirstOrDefault(w => w.GetAttribute("id") == barId);
			if(bar == null || !BarItem.IsMenuBar(bar))
				return null;
			Gdk.Pixbuf result = null;
			var items = BarItem.Of(bar);
			string id = barId + "#";
			var path = (BarItem.MenuOfNewItem(selected) ?? selected).Substring(id.Length).Split('.');
			for(int level = 0; level < path.Length; level++) {
				if(!int.TryParse(path[level], out int index) || index >= items.Count || items[index].IsSeparator)
					break;
				var item = items[index];
				// An empty submenu is opened only from the bar itself, deeper an item without a submenu is just an item
				if(level > 0 && item.Children.Count == 0)
					break;
				var anchor = bounds.FirstOrDefault(b => b.Id == item.Id);
				if(anchor.Width == 0)
					break;
				result = OpenMenu(item, level == 0 ? anchor.X : anchor.X + anchor.Width, level == 0 ? anchor.Y + anchor.Height : anchor.Y, result ?? picture, result, bounds);
				items = item.Children;
			}
			return result;
		}

		private Gdk.Pixbuf OpenMenu(BarItem parent, int x, int y, Gdk.Pixbuf picture, Gdk.Pixbuf previous, List<ElementBounds> bounds)
		{
			var menu = new Gtk.MenuBar { PackDirection = Gtk.PackDirection.Ttb };
			var places = new List<KeyValuePair<string, Gtk.Widget>>();
			foreach(var item in parent.Children) {
				var widget = MenuItem(item);
				places.Add(new KeyValuePair<string, Gtk.Widget>(item.Id, widget));
				menu.Append(widget);
			}
			if(showEmpty || parent.Children.Count == 0) {
				var place = new Gtk.MenuItem();
				place.Add(new Gtk.Label { Markup = "<i><span foreground='#5F6B76'>New item</span></i>", Xalign = 0 });
				places.Add(new KeyValuePair<string, Gtk.Widget>(BarItem.NewItemIn(parent.Id), place));
				menu.Append(place);
			}
			var frame = new Gtk.Frame { ShadowType = Gtk.ShadowType.Out };
			frame.Add(menu);
			var window = new Gtk.Window(gtk_offscreen_window_new());
			try {
				window.Add(frame);
				window.ShowAll();
				Pump();
				using(var popup = TakePicture(window)) {
					if(popup == null)
						return previous;
					var canvas = new Gdk.Pixbuf(Gdk.Colorspace.Rgb, true, 8, Math.Max(picture.Width, x + popup.Width), Math.Max(picture.Height, y + popup.Height));
					canvas.Fill(0);
					picture.CopyArea(0, 0, picture.Width, picture.Height, canvas, 0, 0);
					popup.CopyArea(0, 0, popup.Width, popup.Height, canvas, x, y);
					foreach(var place in places) {
						var found = Bounds(place.Key, place.Value, window);
						if(found.Width == 0)
							continue;
						found.X += x;
						found.Y += y;
						bounds.Add(found);
					}
					previous?.Dispose();
					return canvas;
				}
			} finally {
				window.Destroy();
			}
		}

		private Gtk.MenuItem MenuItem(BarItem item)
		{
			if(item.IsSeparator)
				return new Gtk.SeparatorMenuItem();
			var action = uiManager?.ActionGroups.Select(g => g.GetAction(item.ActionName)).FirstOrDefault(a => a != null);
			// Actions of shared groups are not connected to the manager
			var widget = action != null ? (Gtk.MenuItem)action.CreateMenuItem() : new Gtk.MenuItem(item.Action == null ? item.ActionName : Value(item.Action, "Label") ?? item.ActionName);
			widget.Visible = true;
			if(item.Children.Count > 0 && widget.Child is Gtk.Label label)
				label.LabelProp += "   \u25B8";
			return widget;
		}

		#endregion

		#region Creating controls

		private static IEnumerable<XmlElement> Children(XmlElement element, string name) => element.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name);
		private static string Value(XmlElement element, string name) => Children(element, "property").FirstOrDefault(p => p.GetAttribute("name") == name)?.InnerText;

		/// <summary>Windows, dialogs and empty Bins are replaced with a box: they cannot be nested in another window.</summary>
		private Gtk.Widget CreateRoot(XmlElement view, int depth)
		{
			var type = library.Find(view.GetAttribute("class"));
			if(depth == 0 && Children(view, "action-group").Any())
				CreateActions(view);
			var box = new Gtk.VBox();
			Register(view, box, depth);
			if(type != null && typeof(Gtk.Window).IsAssignableFrom(type) && uint.TryParse(Value(view, "BorderWidth"), out var border))
				box.BorderWidth = border;
			foreach(var child in Children(view, "child").Where(c => c["widget"] != null))
				// The buttons of a dialog are at its bottom, everything else belongs to the contents
				if(child.GetAttribute("internal-child") == "ActionArea")
					box.PackEnd(Create(child["widget"], depth), false, true, 0);
				else
					box.PackStart(Create(child["widget"], depth), true, true, 0);
			if(showEmpty && depth == 0)
				foreach(var slot in EmptySlot.Of(view))
					box.PackStart(CreateEmpty(slot), true, true, 0);
			return box;
		}

		private void Register(XmlElement markup, Gtk.Widget widget, int depth)
		{
			if(depth == 0)
				elements.Add(new KeyValuePair<string, Gtk.Widget>(markup.GetAttribute("id"), widget));
		}

		private Gtk.Widget Create(XmlElement markup, int depth)
		{
			string name = markup.GetAttribute("class");
			Gtk.Widget widget;
			var nested = Document.FindView(name)?.Element;
			if(changedViews.TryGetValue(name, out var changed)) {
				bool isOwn = nested != null;
				nested = Parse(changed);
				if(!isOwn)
					problems.Add(name + " is drawn from its current markup because it has changed since the library was built. What its own code adds is not visible until the library is built.");
			}
			if(nested != null) {
				widget = depth >= MaxDepth ? Placeholder(name, "nesting is too deep") : CreateRoot(nested, depth + 1);
				Register(markup, widget, depth);
				Hidden(markup, widget);
				return widget;
			}
			var type = library.Find(name);
			if(type == null)
				widget = Placeholder(name, "the class was not found in the libraries");
			else if(library.IsOwn(type))
				widget = Placeholder(name, "a class of the project itself without markup");
			else {
				try {
					widget = Instantiate(markup, type);
				} catch(Exception ex) {
					widget = Placeholder(name, ex.GetBaseException().Message);
				}
			}
			Register(markup, widget, depth);
			Hidden(markup, widget);
			if(widget.GetType() == type || type != null && type.IsInstanceOfType(widget)) {
				SetProperties(widget, markup);
				if(widget is Gtk.Container container)
					AddChildren(container, markup, depth);
				if((widget is Gtk.Toolbar || widget is Gtk.MenuBar) && depth == 0)
					RegisterItems((Gtk.Container)widget, markup);
				Finish(widget, markup);
			}
			return widget;
		}

		/// <summary>Separators have no names in GTK, so they are found by their order.</summary>
		private void RegisterItems(Gtk.Container toolbar, XmlElement markup)
		{
			// Of a menu bar only the menus themselves are on the picture, their items are in the popups
			var separators = new Queue<Gtk.Widget>(toolbar.Children.OfType<Gtk.SeparatorToolItem>());
			foreach(var item in BarItem.Of(markup)) {
				var widget = item.IsSeparator ? separators.Count > 0 ? separators.Dequeue() : null
					: item.Action == null ? null : uiManager?.GetWidget("/" + markup.GetAttribute("id") + "/" + item.ActionName);
				if(widget == null)
					continue;
				elements.Add(new KeyValuePair<string, Gtk.Widget>(item.Id, widget));
				if(item.Action != null)
					Hidden(item.Action, widget);
			}
		}

		private void Hidden(XmlElement markup, Gtk.Widget widget)
		{
			if(Value(markup, "Visible") == "False")
				hidden.Add(widget);
		}

		private Gtk.Widget Placeholder(string type, string reason)
		{
			problems.Add("Stub shown instead of " + type + ": " + reason);
			var frame = new Gtk.Frame();
			frame.Add(new Gtk.Label(type.Substring(type.LastIndexOf('.') + 1)));
			return frame;
		}

		private Gtk.Widget Instantiate(XmlElement markup, Type type)
		{
			if(Children(markup, "node").Any() && uiManager != null) {
				var node = Children(markup, "node").First();
				string id = markup.GetAttribute("id");
				uiManager.AddUiFromString("<ui>" + ViewCodeGenerator.UiNode(node, id) + "</ui>");
				return uiManager.GetWidget("/" + id);
			}
			double Number(string property, double other) => double.TryParse(Value(markup, property), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : other;
			if(type == typeof(Gtk.Table))
				return new Gtk.Table((uint)Number("NRows", 1), (uint)Number("NColumns", 1), false);
			if(type == typeof(Gtk.Alignment))
				return new Gtk.Alignment(0.5f, 0.5f, 1, 1);
			if(type == typeof(Gtk.Arrow))
				return new Gtk.Arrow(Gtk.ArrowType.Right, Gtk.ShadowType.Out);
			if(type == typeof(Gtk.FileChooserButton))
				return new Gtk.FileChooserButton("", Gtk.FileChooserAction.Open);
			if(type == typeof(Gtk.ComboBox) && Value(markup, "IsTextCombo") == "True")
				return Fill(Gtk.ComboBox.NewText(), markup);
			if(type == typeof(Gtk.ComboBoxEntry) && Value(markup, "IsTextCombo") == "True")
				return Fill(Gtk.ComboBoxEntry.NewText(), markup);

			var constructor = type.GetConstructors().Where(c => c.GetParameters().All(p => p.IsOptional)).OrderBy(c => c.GetParameters().Length).FirstOrDefault();
			if(constructor != null)
				return (Gtk.Widget)constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
			if(typeof(Gtk.SpinButton).IsAssignableFrom(type) || typeof(Gtk.Scale).IsAssignableFrom(type))
				return (Gtk.Widget)Activator.CreateInstance(type, Number("Lower", 0), Number("Upper", 100), Number("StepIncrement", 1));
			if(typeof(Gtk.RadioButton).IsAssignableFrom(type) || typeof(Gtk.Expander).IsAssignableFrom(type))
				return (Gtk.Widget)Activator.CreateInstance(type, "");
			throw new MissingMethodException("no constructor without arguments");
		}

		private static Gtk.ComboBox Fill(Gtk.ComboBox combo, XmlElement markup)
		{
			foreach(var item in (Value(markup, "Items") ?? "").Split('\n').Where(i => i.Length > 0))
				combo.AppendText(item);
			return combo;
		}

		private void Finish(Gtk.Widget widget, XmlElement markup)
		{
			if(widget is Gtk.TextView text && Value(markup, "Text") != null)
				text.Buffer.Text = Value(markup, "Text");
			if(widget is Gtk.RadioButton radio && Value(markup, "Group") is string group) {
				if(radioGroups.TryGetValue(group, out var first))
					radio.Group = first.Group;
				else
					radioGroups[group] = radio;
				if(Value(markup, "Active") == "True")
					radio.Active = true;
			}
			if(!(widget is Gtk.Button button) || widget is Gtk.CheckButton)
				return;
			string kind = Value(markup, "Type");
			if(kind == "StockItem" && Value(markup, "StockId") is string stock) {
				button.UseStock = true;
				button.UseUnderline = true;
				button.Label = stock;
			}
			if(kind == "TextAndIcon" && LoadImage(Value(markup, "Icon")) is Gdk.Pixbuf icon)
				button.Image = new Gtk.Image(icon);
		}

		private void AddChildren(Gtk.Container parent, XmlElement markup, int depth)
		{
			Gtk.Widget page = null;
			var empty = showEmpty && depth == 0 ? EmptySlot.Of(markup) : new EmptySlot[0];
			foreach(var child in Children(markup, "child")) {
				var content = child["widget"];
				if(content == null) {
					page = empty.FirstOrDefault(s => s.Child == child) is EmptySlot slot ? AddEmpty(parent, slot) : null;
					continue;
				}
				var packing = child["packing"];
				string role = packing == null ? null : Value(packing, "type");
				if(content.GetAttribute("class") == "Gtk.Viewport" && parent is Gtk.ScrolledWindow && !Children(content, "child").Any(c => c["widget"] != null) && !(showEmpty && depth == 0))
					continue;
				var widget = Create(content, depth);
				try {
					if(child.HasAttribute("internal-child") && parent is Gtk.Box box) {
						// Dialog buttons
						box.PackEnd(widget, false, true, 0);
					} else if(role == "tab" && parent is Gtk.Notebook notebook) {
						if(page == null)
							notebook.Add(page = new Gtk.Label());
						notebook.SetTabLabel(page, widget);
						tabPages[widget] = page;
						page = null;
					} else if(role == "label_item" && parent is Gtk.Frame frame) {
						frame.LabelWidget = widget;
					} else if(role == "label_item" && parent is Gtk.Expander expander) {
						expander.LabelWidget = widget;
					} else {
						if(parent is Gtk.CheckButton check && check.Child != null)
							check.Remove(check.Child);
						parent.Add(widget);
						page = widget;
						if(packing != null)
							SetProperties(parent[widget], packing);
					}
				} catch(Exception ex) {
					problems.Add(content.GetAttribute("id") + " was not added to " + markup.GetAttribute("id") + ": " + ex.GetBaseException().Message);
				}
			}
			foreach(var slot in empty.Where(s => s.Child == null))
				AddEmpty(parent, slot);
			// Empty slots take the extra space only if nothing else does, otherwise the layout would differ from the program
			if(parent is Gtk.Box line && !(parent is Gtk.ButtonBox) && !line.Children.Any(c => !(c is EmptyArea) && ((Gtk.Box.BoxChild)line[c]).Expand))
				foreach(var area in line.Children.OfType<EmptyArea>())
					((Gtk.Box.BoxChild)line[area]).Expand = true;
		}

		private Gtk.Widget CreateEmpty(EmptySlot slot)
		{
			var area = new EmptyArea();
			elements.Add(new KeyValuePair<string, Gtk.Widget>(slot.Id, area));
			return area;
		}

		private Gtk.Widget AddEmpty(Gtk.Container parent, EmptySlot slot)
		{
			// A composite control may fill the slot with its own contents
			if(parent is Gtk.CheckButton check && check.Child != null)
				check.Remove(check.Child);
			if(parent is Gtk.Bin bin && bin.Child != null)
				return null;
			if(slot.IsButton && parent is Gtk.Toolbar toolbar) {
				var place = new Gtk.ToolItem { new Gtk.Label { Markup = "<i><span foreground='#5F6B76'>New button</span></i>", Xpad = 6, Ypad = 6 } };
				elements.Add(new KeyValuePair<string, Gtk.Widget>(slot.Id, place));
				toolbar.Insert(place, -1);
				return place;
			}
			if(slot.IsButton && parent is Gtk.MenuBar menuBar) {
				var place = new Gtk.MenuItem();
				place.Add(new Gtk.Label { Markup = "<i><span foreground='#5F6B76'>New menu</span></i>" });
				elements.Add(new KeyValuePair<string, Gtk.Widget>(slot.Id, place));
				menuBar.Append(place);
				return place;
			}
			var area = CreateEmpty(slot);
			if(parent is Gtk.Table table)
				table.Attach(area, (uint)slot.Column, (uint)slot.Column + 1, (uint)slot.Row, (uint)slot.Row + 1, Gtk.AttachOptions.Fill, Gtk.AttachOptions.Fill, 0, 0);
			else if(parent is Gtk.ScrolledWindow scroll)
				scroll.AddWithViewport(area);
			else if(parent is Gtk.Box box)
				box.PackStart(area, false, true, 0);
			else
				parent.Add(area);
			return area;
		}

		/// <summary>An empty slot: light hatching in a dashed frame.</summary>
		private sealed class EmptyArea : Gtk.DrawingArea
		{
			public EmptyArea() => SetSizeRequest(20, 20);

			protected override bool OnExposeEvent(Gdk.EventExpose e)
			{
				int width = Allocation.Width, height = Allocation.Height;
				using(var gc = new Gdk.GC(e.Window)) {
					gc.RgbFgColor = new Gdk.Color(0xF4, 0xF6, 0xF8);
					e.Window.DrawRectangle(gc, true, 0, 0, width, height);
					gc.RgbFgColor = new Gdk.Color(0xDC, 0xE2, 0xE8);
					for(int x = -height; x < width; x += 8)
						e.Window.DrawLine(gc, x, height, x + height, 0);
					gc.RgbFgColor = new Gdk.Color(0x8A, 0x97, 0xA5);
					gc.SetLineAttributes(1, Gdk.LineStyle.OnOffDash, Gdk.CapStyle.Butt, Gdk.JoinStyle.Miter);
					e.Window.DrawRectangle(gc, false, 0, 0, width - 1, height - 1);
				}
				return true;
			}
		}

		#endregion

		#region Properties

		private void SetProperties(object target, XmlElement markup)
		{
			var type = target.GetType();
			foreach(var element in Children(markup, "property")) {
				string name = element.GetAttribute("name");
				if(skipped.Contains(name) && !(target is Gtk.Table && !(target.GetType() == typeof(Gtk.Table)) && name.StartsWith("N")))
					continue;
				if(name == "ButtonStyle" && target is Gtk.Toolbar)
					name = "ToolbarStyle";
				var property = Find(type, name);
				try {
					if(property == null) {
						if(target is Gtk.SpinButton spin && Find(typeof(Gtk.Adjustment), name) is PropertyInfo limit)
							limit.SetValue(spin.Adjustment, double.Parse(element.InnerText, CultureInfo.InvariantCulture), null);
						continue;
					}
					if(property.GetSetMethod() == null)
						continue;
					object value = Convert(element.InnerText, property.PropertyType);
					if(value != null)
						property.SetValue(target, value, null);
				} catch(Exception ex) {
					problems.Add("Property " + type.Name + "." + name + " was not applied: " + ex.GetBaseException().Message);
				}
			}
		}

		/// <summary>Properties are searched from the derived class to the base: controls sometimes have properties that hide the base ones.</summary>
		private static PropertyInfo Find(Type type, string name)
		{
			for(; type != null; type = type.BaseType) {
				var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
				if(property != null)
					return property;
			}
			return null;
		}

		private object Convert(string text, Type type)
		{
			var culture = CultureInfo.InvariantCulture;
			if(type.IsEnum)
				return Enum.ToObject(type, text.Split('|', ',').Select(p => p.Trim()).Where(p => p.Length > 0)
					.Aggregate(0L, (sum, p) => sum | System.Convert.ToInt64(Enum.Parse(type, p))));
			if(type == typeof(DateTime))
				return new DateTime(long.Parse(text, culture));
			if(type == typeof(TimeSpan))
				return new TimeSpan(long.Parse(text, culture));
			if(type == typeof(string[]))
				return text.Split('\n');
			if(type == typeof(Gdk.Pixbuf))
				return LoadImage(text);
			return System.Convert.ChangeType(text, type, culture);
		}

		private Gdk.Pixbuf LoadImage(string source)
		{
			if(string.IsNullOrEmpty(source))
				return null;
			int colon = source.IndexOf(':');
			string kind = colon < 0 ? "" : source.Substring(0, colon);
			string name = source.Substring(colon + 1);
			try {
				if(kind == "resource") {
					using(var stream = library.OpenResource(name)) {
						if(stream != null)
							return new Gdk.Pixbuf(stream);
					}
				} else if(kind == "file") {
					string root = Document.Xml.SelectSingleNode("/stetic-interface/configuration/images-root-path")?.InnerText ?? "..";
					return new Gdk.Pixbuf(Path.GetFullPath(Path.Combine(library.SteticFolder, root, name)));
				} else if(name.LastIndexOf(' ') is int space && space > 0) {
					var size = (Gtk.IconSize)Enum.Parse(typeof(Gtk.IconSize), name.Substring(space + 1));
					string id = name.Substring(0, space);
					if(StockIcon(id, size) is Gdk.Pixbuf icon)
						return icon;
					Gtk.Icon.SizeLookup(size, out int width, out int _);
					return Gtk.IconTheme.Default.LoadIcon(id, width, 0);
				}
			} catch(Exception ex) when(ex is GLib.GException || ex is IOException || ex is ArgumentException) {
			}
			problems.Add("Picture not found: " + source);
			return null;
		}

		private void AddProjectIcons()
		{
			if(iconsAdded)
				return;
			iconsAdded = true;
			var factory = new Gtk.IconFactory();
			foreach(var icon in Document.Xml.SelectNodes("/stetic-interface/icon-factory/icon-set").OfType<XmlElement>()) {
				var source = icon["source"];
				if(source != null && LoadImage(Value(source, "Image")) is Gdk.Pixbuf image)
					factory.Add(icon.GetAttribute("id"), new Gtk.IconSet(image));
			}
			factory.AddDefault();
			// The project may have its own pictures for the icons used above
			stockIcons.Clear();
		}

		private void CreateActions(XmlElement view)
		{
			uiManager = new Gtk.UIManager();
			int index = 0;
			foreach(var markup in Children(view, "action-group")) {
				var group = new Gtk.ActionGroup(markup.GetAttribute("name"));
				foreach(var action in Children(markup, "action")) {
					string id = action.GetAttribute("id"), label = Value(action, "Label"), tooltip = Value(action, "Tooltip"), stock = Value(action, "StockId");
					Gtk.Action created;
					switch(Value(action, "Type")) {
						case "Radio": created = new Gtk.RadioAction(id, label, tooltip, stock, 0); break;
						case "Toggle": created = new Gtk.ToggleAction(id, label, tooltip, stock); break;
						default: created = new Gtk.Action(id, label, tooltip, stock); break;
					}
					if(Value(action, "ShortLabel") is string shortLabel)
						created.ShortLabel = shortLabel;
					created.Sensitive = Value(action, "Sensitive") != "False";
					created.IsImportant = Value(action, "IsImportant") == "True";
					if(created is Gtk.ToggleAction toggle && !(created is Gtk.RadioAction)) {
						toggle.DrawAsRadio = Value(action, "DrawAsRadio") == "True";
						toggle.Active = Value(action, "Active") == "True";
					}
					group.Add(created);
				}
				uiManager.InsertActionGroup(group, index++);
			}
		}

		#endregion
	}
}

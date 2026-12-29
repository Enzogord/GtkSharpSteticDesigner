using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The edit is not possible. The text is meant for the user, and the markup is left unchanged.</summary>
	public sealed class EditException : Exception
	{
		public EditException(string message) : base(message) { }
	}

	/// <summary>The edit is possible, but the user has to agree to it first. The markup is left unchanged.</summary>
	public sealed class EditHeldException : Exception { }

	public enum Place { Auto, Inside, Before, After }

	/// <summary>
	/// Edits of a single view with undo. Each edit is either applied as a whole and passes
	/// the generator check, or changes nothing.
	/// </summary>
	public sealed partial class ViewEditor
	{
		private static readonly string[] singleChild = { "Gtk.Frame", "Gtk.Alignment", "Gtk.ScrolledWindow", "Gtk.Viewport", "Gtk.Expander", "Gtk.EventBox", "Gtk.Bin" };
		private static readonly string[] scrollable = { "Gtk.TreeView", "Gtk.TextView", "Gtk.IconView", "Gtk.Viewport", "Gtk.Layout" };

		/// <summary>The renderer does not draw larger pictures.</summary>
		public const int MaxDesignSize = 8000;

		private readonly SteticView view;
		private readonly SteticDocument document;
		private readonly TypeCatalog catalog;
		private readonly Conventions conventions;
		private readonly PackingRules packing;
		private readonly Stack<string> undo = new Stack<string>();
		private readonly Stack<string> redo = new Stack<string>();
		private readonly NameHistory names;

		public ViewEditor(SteticDocument document, SteticView view, TypeCatalog catalog, Conventions conventions)
		{
			this.document = document;
			this.view = view;
			this.catalog = catalog;
			this.conventions = conventions;
			packing = new PackingRules(catalog, conventions);
			names = new NameHistory(view.SavedMarkup);
		}

		/// <summary>The same view in a re-read file; the edit history is kept.</summary>
		public ViewEditor(ViewEditor previous, SteticDocument document, SteticView view, TypeCatalog catalog, Conventions conventions) : this(document, view, catalog, conventions)
		{
			undo = previous.undo;
			redo = previous.redo;
			names = previous.names;
			lastTask = previous.lastTask;
			lastMarkup = previous.lastMarkup;
			lastCount = previous.lastCount;
		}

		/// <summary>
		/// How many characters of markup the steps of undo may take, the oldest steps are forgotten beyond it. Each step keeps
		/// the whole view, a large one takes hundreds of thousands of characters.
		/// </summary>
		public int HistoryLimit { get; set; } = 16 * 1024 * 1024;
		/// <summary>These many steps are kept whatever their size.</summary>
		private const int KeptSteps = 20;

		private void Trim()
		{
			var steps = undo.ToArray();
			long size = 0;
			int kept = 0;
			// The newest step goes first
			while(kept < steps.Length && ((size += steps[kept].Length) <= HistoryLimit || kept < KeptSteps))
				kept++;
			if(kept == steps.Length)
				return;
			Restore(undo, steps.Take(kept).ToArray());
			lastCount -= steps.Length - kept;
			names.Keep(undo.Concat(redo).Concat(new[] { Root.OuterXml, view.SavedMarkup }));
		}

		/// <summary>Edits that would change the view throw EditHeldException instead.</summary>
		public bool IsHeld { get; set; }
		public bool CanUndo => undo.Count > 0;
		public bool CanRedo => redo.Count > 0;
		private XmlElement Root => view.Element;

		public void Undo() => Step(undo, redo);
		public void Redo() => Step(redo, undo);

		private void Step(Stack<string> from, Stack<string> to)
		{
			if(from.Count == 0)
				return;
			if(IsHeld)
				throw new EditHeldException();
			to.Push(Root.OuterXml);
			view.Replace(from.Pop());
			names.Return(Root.OuterXml);
		}

		private T Change<T>(Func<T> edit)
		{
			string before = Root.OuterXml;
			var problemsBefore = Problems();
			var choices = packing.Choices(Root);
			try {
				T result = edit();
				if(Root.OuterXml == before)
					return result;
				packing.Apply(Root, choices, WritePacking);
				var problem = Problems().Except(problemsBefore).FirstOrDefault();
				if(problem != null)
					throw new EditException(problem);
				if(IsHeld)
					throw new EditHeldException();
				undo.Push(before);
				redo.Clear();
				names.Remember(Root.OuterXml);
				// Several edits made together are one step, it is counted when all of them are made
				if(!grouping)
					Trim();
				return result;
			} catch {
				if(Root.OuterXml != before)
					view.Replace(before);
				names.Return(before);
				throw;
			}
		}

		private void Change(Action edit) => Change<object>(() => {
			edit();
			return null;
		});

		private IReadOnlyList<string> Problems()
		{
			try {
				return ViewCodeGenerator.Generate(Root, catalog).Warnings;
			} catch(GenerationException ex) {
				return new[] { ex.Message };
			}
		}

		/// <summary>A control of the view or the action of a toolbar button.</summary>
		public XmlElement Find(string id) => BarItem.IsItem(id) ? OwnAction(id) : Markup.Widgets(Root).FirstOrDefault(w => w.Id() == id) ?? throw new EditException("There is no element " + id);

		#region Properties and events

		/// <summary>isDefault says that the control has this value without the markup. Such a value of a library control is not written.</summary>
		public void SetProperty(string id, string name, string value, bool isDefault = false) => Change(() => {
			var widget = Find(id);
			if(IsAction(widget)) {
				ChangeAction(widget, name, value);
				return;
			}
			if(isDefault && Describe(widget)?.FindProperty(name) == null && LibraryIndex(widget, name) < 0) {
				Erase(widget, name);
				return;
			}
			if(name == "MnemonicWidget" && Markup.Widgets(Root).All(w => w.Id() != value))
				throw new EditException("There is no element " + value);
			bool button = catalog.Is(widget.Class(), "Gtk.Button") && !catalog.Is(widget.Class(), "Gtk.CheckButton");
			if(button && name == "Type") {
				ButtonKind(widget, value);
				return;
			}
			if(name == "HasLabel" && Is(widget, "Gtk.CheckButton")) {
				ShowLabel(widget, value != "False");
				return;
			}
			if(name == "ShowScrollbars") {
				ShowScrollbars(widget, value == "True");
				return;
			}
			if((name == "NRows" || name == "NColumns") && Is(widget, "Gtk.Table")) {
				if(!int.TryParse(value, out int count) || count < 1)
					throw new EditException("A table needs at least one row and one column");
				for(int i = Number(widget, name, 1) - 1; i >= count; i--)
					RemoveLine(widget, name == "NColumns", i);
			}
			if(Is(widget, "Gtk.ButtonBox") && name == "Size") {
				ResizeButtons(widget, Count(value));
				return;
			}
			if(Is(widget, "Gtk.Dialog") && (name == "Buttons" || name == "HelpButton")) {
				DialogButtons(widget, name, value);
				return;
			}
			// Stetic shows this property of a toolbar under another name
			if(name == "ButtonIconSize" && Is(widget, "Gtk.Toolbar")) {
				if(value == "Default") {
					Erase(widget, "IconSize");
					return;
				}
				name = "IconSize";
			}
			if(name == "CurrentPage" && Is(widget, "Gtk.Notebook") && int.TryParse(value, out int page))
				value = Math.Max(0, Math.Min(page, Slots(widget).Count - 1)).ToString(CultureInfo.InvariantCulture);
			Write(widget, name, value);
			if(name == "NRows" || name == "NColumns")
				SyncCells(widget);
			if(name == "Group" && Is(widget, "Gtk.RadioButton"))
				JoinGroup(widget, value);
			if(name == "Active" && value == "True" && Is(widget, "Gtk.RadioButton") && widget.Value("Group") is string group)
				foreach(var other in Markup.Widgets(Root).Where(w => w != widget && Is(w, "Gtk.RadioButton") && w.Value("Group") == group))
					Erase(other, "Active");
			if(name == "Alpha" && Is(widget, "Gtk.ColorButton"))
				if(value == "-1")
					Erase(widget, "UseAlpha");
				else
					Write(widget, "UseAlpha", "True");
			if(Is(widget, "Gtk.Calendar") && calendarOptions.TryGetValue(name, out int option)) {
				int shown = Number(widget, "DisplayOptions", 0);
				Write(widget, "DisplayOptions", (value == "True" ? shown | option : shown & ~option).ToString(CultureInfo.InvariantCulture));
			}
			if(name == "HasDefault" && value == "True")
				Write(widget, "CanDefault", "True");
			if(name == "CanDefault" && value == "False")
				Erase(widget, "HasDefault");
			if(button && name == "Icon" && widget.Value("Type") != "TextAndIcon")
				ButtonKind(widget, "TextAndIcon");
			if(button && name == "StockId")
				ButtonKind(widget, "StockItem");
		});

		private static readonly Dictionary<string, int> calendarOptions = new Dictionary<string, int> { ["ShowHeading"] = 1, ["ShowDayNames"] = 2, ["NoMonthChange"] = 4, ["ShowWeekNumbers"] = 8 };

		private static int Count(string value) =>
			int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count >= 0 && count <= 100 ? count : throw new EditException("The number of buttons must be from 0 to 100");

		/// <summary>The first button of a group is the active one.</summary>
		private void JoinGroup(XmlElement radio, string group)
		{
			var others = Markup.Widgets(Root).Where(w => w != radio && Is(w, "Gtk.RadioButton") && w.Value("Group") == group).ToList();
			if(others.Count == 0)
				Write(radio, "Active", "True");
			else if(others.Any(o => o.Value("Active") == "True"))
				Erase(radio, "Active");
		}

		/// <summary>Adds new buttons to the end or deletes the last ones.</summary>
		private void ResizeButtons(XmlElement box, int count)
		{
			var buttons = Slots(box);
			foreach(var extra in buttons.Skip(count))
				if(extra["widget"] != null)
					Remove(extra);
				else
					Markup.Remove(extra);
			for(int i = buttons.Count; i < count; i++) {
				var child = Markup.New(Root, "child");
				child.AppendChild(Create("Gtk.Button", out var button));
				if(((XmlElement)box.ParentNode).GetAttribute("internal-child") == "ActionArea")
					Write(button, "ResponseId", "0");
				Attach(child, box.Id(), Place.Inside);
			}
			Write(box, "Size", count.ToString(CultureInfo.InvariantCulture));
		}

		private void DialogButtons(XmlElement dialog, string name, string value)
		{
			var box = dialog.Elements("child").FirstOrDefault(c => c.GetAttribute("internal-child") == "ActionArea")?["widget"] ?? throw new EditException("The dialog has no place for buttons");
			var help = Slots(box).FirstOrDefault(c => c["widget"]?.Value("StockId") == "gtk-help");
			if(name == "Buttons") {
				ResizeButtons(box, Math.Max(1, Count(value)) + (help == null ? 0 : 1));
			} else if(value != "True" && help != null) {
				Remove(help);
			} else if(value == "True" && help == null) {
				var child = Markup.New(Root, "child");
				child.AppendChild(Create("Gtk.Button", out var button));
				ButtonKind(button, "StockItem");
				Write(button, "StockId", "gtk-help");
				Write(button, "label", "gtk-help");
				Write(button, "ResponseId", "-11");
				Attach(child, box.Id(), Place.Inside);
				MoveTo(child, 0);
				Write(box, "Size", Slots(box).Count.ToString(CultureInfo.InvariantCulture));
			}
			Write(dialog, name, name == "Buttons" ? Math.Max(1, Count(value)).ToString(CultureInfo.InvariantCulture) : value);
		}

		/// <summary>Changes the size of the view in the designer. Null keeps that side as it is.</summary>
		public void Resize(int? width, int? height) => Change(() => {
			foreach(var side in new[] { width, height })
				if(side < 1 || side > MaxDesignSize)
					throw new EditException("The design size must be from 1 to " + MaxDesignSize);
			var old = Root.GetAttribute("design-size").Split(' ');
			string Side(int? value, int index) => value?.ToString(CultureInfo.InvariantCulture) ?? (old.Length == 2 ? old[index] : "300");
			Root.SetAttribute("design-size", Side(width, 0) + " " + Side(height, 1));
		});

		private void ButtonKind(XmlElement widget, string kind)
		{
			if(!new[] { "TextOnly", "TextAndIcon", "StockItem", "Custom" }.Contains(kind))
				throw new EditException("Button kind: TextOnly, TextAndIcon, StockItem or Custom");
			string old = widget.Value("Type");
			if(kind == "Custom" && old == kind)
				return;
			if(old == "Custom")
				DropContents(widget);
			if(kind == "Custom") {
				Erase(widget, "Label", "UseUnderline", "Icon", "UseStock", "StockId", "label");
				Write(widget, "Type", kind);
				return;
			}
			bool isStock = widget.Value("Type") == "StockItem";
			Write(widget, "Type", kind);
			if(kind == "StockItem") {
				Erase(widget, "Label", "Icon", "UseUnderline", "label");
				Write(widget, "UseStock", "True");
				if(widget.Value("StockId") == null)
					Write(widget, "StockId", "gtk-ok");
				Write(widget, "label", widget.Value("StockId"));
				return;
			}
			Erase(widget, "UseStock", "StockId", "label");
			if(widget.Property("Label") == null)
				Write(widget, "Label", widget.Id());
			if(isStock)
				Write(widget, "UseUnderline", "True");
			if(kind == "TextOnly")
				Erase(widget, "Icon");
		}

		/// <summary>A check button without its text gets an empty place for other contents.</summary>
		private void ShowLabel(XmlElement widget, bool show)
		{
			if(show == (widget.Value("HasLabel") != "False"))
				return;
			if(show)
				DropContents(widget);
			Write(widget, "HasLabel", show ? "True" : "False");
			if(!show && EmptySlot.IsContainer(widget))
				Markup.Insert(widget, NewEmpty(), null);
			if(show && widget.Property("Label") == null)
				Write(widget, "Label", widget.Id());
		}

		private void DropContents(XmlElement button)
		{
			foreach(var child in Slots(button).Where(c => c["widget"] != null))
				Remove(child);
			foreach(var child in Slots(button))
				Markup.Remove(child);
		}

		/// <summary>Removes the property from the markup or returns it to the value that a new control has.</summary>
		public void ResetProperty(string id, string name) => Change(() => {
			var widget = Find(id);
			if(IsAction(widget)) {
				ChangeAction(widget, name, null);
				return;
			}
			if(name == "ShowScrollbars") {
				ShowScrollbars(widget, false);
				return;
			}
			if(name == "HasLabel" && Is(widget, "Gtk.CheckButton")) {
				ShowLabel(widget, true);
				return;
			}
			if((Describe(widget)?.FindProperty(name)?.Reset ?? (LibraryIndex(widget, name) < 0 ? null : catalog.InitialValue(widget.Class(), name))) is string value)
				Write(widget, name, value);
			else
				Erase(widget, name);
			if(name == "Alpha")
				Erase(widget, "UseAlpha");
			if(name == "NRows" || name == "NColumns")
				SyncCells(widget);
		});

		public void SetPacking(string id, string name, string value) => Change(() => {
			var child = ChildOf(Find(id));
			var packing = child["packing"];
			if(packing == null) {
				packing = Markup.New(child, "packing");
				Markup.InsertAfter(child, packing, child["widget"]);
			}
			var parent = (XmlElement)child.ParentNode;
			if(name == "Position") {
				if(!int.TryParse(value, out int position) || position < 0)
					throw new EditException("The position must be a whole number, zero or greater");
				MoveTo(child, position);
				return;
			}
			if(name.EndsWith("Attach") && (!uint.TryParse(value, out uint attach) || attach > 200))
				throw new EditException("A table cell is given by a whole number");
			// Stetic chooses the packing itself while AutoSize is on
			if(packing.Property("AutoSize") != null && (name == "Expand" || name == "Fill" || name.EndsWith("Options")))
				Write(packing, "AutoSize", "False");
			string packType = packing.Value("PackType") ?? "Start";
			WritePacking(packing, name, value);
			if(name == "PackType" && value != packType && Is(parent, "Gtk.Box") && !Is(parent, "Gtk.ButtonBox")) {
				// Stetic writes the elements packed from the end after all the others
				var others = Slots(parent).Where(c => c != child).ToList();
				int first = others.FindIndex(c => c["packing"]?.Value("PackType") == "End");
				MoveTo(child, first < 0 ? others.Count : first);
			}
			if(name.EndsWith("Attach")) {
				CheckCell(parent, packing);
				SyncCells(parent);
			}
		});

		private static readonly string[] options = { "Expand", "Shrink", "Fill" };

		/// <summary>The options of a table cell are written twice: together and one by one.</summary>
		private void WritePacking(XmlElement packing, string name, string value)
		{
			string axis = name.Substring(0, 1);
			bool one = options.Any(o => name == "X" + o || name == "Y" + o);
			if(!one && name != "XOptions" && name != "YOptions") {
				Write(packing, name, value);
				return;
			}
			var flags = new HashSet<string>((one ? packing.Value(axis + "Options") ?? "Expand, Fill" : value).Split(',', '|').Select(o => o.Trim()));
			if(one && value == "True")
				flags.Add(name.Substring(1));
			else if(one)
				flags.Remove(name.Substring(1));
			string text = string.Join(", ", options.Where(flags.Contains));
			Write(packing, axis + "Options", text.Length == 0 ? "0" : text);
			foreach(var option in options)
				Write(packing, axis + option, flags.Contains(option) ? "True" : "False");
		}

		public void ResetPacking(string id, string name) => Change(() => {
			if(name == "Position")
				throw new EditException("The position can only be changed");
			if(ChildOf(Find(id))["packing"] is XmlElement packing) {
				if(name == "XOptions" || name == "YOptions")
					WritePacking(packing, name, "Expand, Fill");
				else
					Erase(packing, name);
				if(name.EndsWith("Attach")) {
					CheckCell((XmlElement)packing.ParentNode.ParentNode, packing);
					SyncCells((XmlElement)packing.ParentNode.ParentNode);
				}
			}
		});

		/// <summary>An empty handler removes the subscription.</summary>
		public void SetSignal(string id, string name, string handler) => Change(() => {
			var widget = Find(id);
			var signal = widget.Elements("signal").FirstOrDefault(s => s.GetAttribute("name") == name);
			if(string.IsNullOrWhiteSpace(handler)) {
				if(signal != null)
					Markup.Remove(signal);
				return;
			}
			CheckIdentifier(handler);
			if(signal == null) {
				signal = Markup.New(widget, "signal", "name", name, "handler", handler);
				var last = widget.ChildNodes.OfType<XmlElement>().LastOrDefault(e => e.LocalName == "signal" || e.LocalName == "property" || e.LocalName == "action-group");
				Markup.InsertAfter(widget, signal, last);
			} else {
				string old = signal.GetAttribute("handler");
				signal.SetAttribute("handler", handler);
				if(old != handler && !Handlers(Root).Contains(old))
					names.Rename(old, handler, true);
			}
		});

		public void Rename(string id, string name) => Change(() => {
			var widget = Find(id);
			if(IsAction(widget)) {
				if(name == widget.Id())
					return;
				CheckIdentifier(name);
				if(Ids().Contains(name))
					throw new EditException("The name " + name + " is already taken");
				RenameAction(widget, name);
				return;
			}
			if(widget == Root)
				throw new EditException("The name of the view itself is changed with \"Rename...\" in the list of views: its class and the code that uses it are renamed together");
			if(name == id)
				return;
			CheckIdentifier(name);
			if(Ids().Contains(name))
				throw new EditException("The name " + name + " is already taken");
			widget.SetAttribute("id", name);
			names.Rename(id, name, false);
			if(widget.ParentNode.ParentNode is XmlElement table && Is(table, "Gtk.Table")) {
				var cell = (XmlElement)widget.ParentNode;
				Markup.Remove(cell);
				InsertByName(table, cell);
			}
			foreach(var node in widget.Elements("node").Where(n => n.GetAttribute("name") == id))
				node.SetAttribute("name", name);
			foreach(var other in Markup.Widgets(Root).Where(w => w.Value("MnemonicWidget") == id))
				other.Property("MnemonicWidget").InnerText = name;
		});

		private static void CheckIdentifier(string name)
		{
			if(!Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{Nd}_]*$"))
				throw new EditException("\"" + name + "\" is not a valid C# name");
		}

		private ControlDescription Describe(XmlElement owner) =>
			owner.LocalName == "packing" ? ControlDescription.For(catalog.FindPackingType(((XmlElement)owner.ParentNode.ParentNode).Class()), catalog) : IsAction(owner) ? ControlDescription.Find("Gtk.Action") : ControlDescription.For(owner.Class(), catalog);

		/// <summary>The number of a property among those that the library adds to the control, -1 for other properties.</summary>
		private int LibraryIndex(XmlElement owner, string name) =>
			owner.LocalName != "widget" ? -1 : catalog.LibraryProperties(owner.Class()).TakeWhile(p => p.Name != name).Count() is int index && index < catalog.LibraryProperties(owner.Class()).Count ? index : -1;

		/// <summary>Writes a property where Stetic would write it. A value that Stetic leaves out is left out here too.</summary>
		private void Write(XmlElement owner, string name, string value)
		{
			var description = Describe(owner);
			var known = description?.FindProperty(name);
			value = known?.Normalize(value) ?? value;
			if(known != null && known.Default == value) {
				Erase(owner, name);
				return;
			}
			var property = owner.Property(name);
			if(property == null) {
				int own = known == null ? LibraryIndex(owner, name) : -1;
				bool translatable = known?.IsTranslatable ?? (own >= 0 ? catalog.LibraryProperties(owner.Class())[own].IsTranslatable : owner.LocalName == "widget" && conventions.IsTranslatable(name));
				property = Markup.NewProperty(owner, name, value, translatable);
				var before = known != null ? description.PropertyBefore(owner, name) : own >= 0 ? owner.Elements("property").FirstOrDefault(p => LibraryIndex(owner, p.GetAttribute("name")) > own)
					: name == "label" ? null : conventions.PropertyBefore(owner, name);
				if(before != null)
					Markup.Insert(owner, property, before);
				else
					Markup.InsertAfter(owner, property, owner.Elements("property").LastOrDefault() ?? owner.Elements("action-group").LastOrDefault());
			} else if(property.InnerText != value) {
				property.InnerText = value;
				if(value.Length == 0)
					property.IsEmpty = true;
			}
		}

		private static void Erase(XmlElement owner, params string[] names)
		{
			foreach(var property in owner.Elements("property").Where(p => names.Contains(p.GetAttribute("name"))).ToList())
				Markup.Remove(property);
		}

		#endregion

		#region Adding, moving, deleting

		private bool Is(XmlElement widget, string type) => catalog.Is(widget.Class(), type);

		private static XmlElement ChildOf(XmlElement widget)
		{
			if(IsAction(widget))
				throw new EditException("This is possible only for controls, not for buttons of a toolbar");
			if(!(widget.ParentNode is XmlElement child) || child.LocalName != "child")
				throw new EditException("The view itself cannot be moved or packed");
			if(child.HasAttribute("internal-child"))
				throw new EditException("This is a part of the dialog, it cannot be moved or deleted");
			return child;
		}

		private static string Role(XmlElement child) => child["packing"]?.Value("type");

		/// <summary>The contents of a container without labels and internal parts.</summary>
		private static List<XmlElement> Slots(XmlElement container) =>
			EmptySlot.Children(container);

		/// <summary>Whether the container can take one more element.</summary>
		public bool Accepts(XmlElement container)
		{
			string type = container.Class();
			if(!type.StartsWith("Gtk.") && "Gtk." + EmptySlot.WrappedName(type) != catalog.GtkBase(type) && catalog.Find(type)?.Library?.AllowsChildren != true && !conventions.HasChildren(type) || document.FindView(type) != null)
				return false;
			if(new[] { "Gtk.Box", "Gtk.Table", "Gtk.Notebook", "Gtk.Fixed" }.Any(t => Is(container, t)))
				return true;
			container = Inner(container);
			int count = Slots(container).Count(c => c["widget"] != null);
			if(Is(container, "Gtk.Paned"))
				return count < 2;
			bool single = EmptySlot.IsOpenButton(container) || singleChild.Contains(catalog.GtkBase(container.Class())) || container == Root && Is(container, "Gtk.Window") && !Is(container, "Gtk.Dialog");
			return single && count == 0;
		}

		/// <summary>Adds a control inside the target or next to it and returns its name.</summary>
		public string Add(string type, string targetId, Place place = Place.Auto) => Change(() => {
			if(catalog.Find(type) == null && document.FindView(type) == null)
				throw new EditException("Class " + type + " was not found in the project libraries");
			if(catalog.Find(type) != null && !catalog.Is(type, "Gtk.Widget") || catalog.Is(type, "Gtk.Window"))
				throw new EditException(type + " cannot be placed inside a view");
			CheckNesting(type);
			CheckNotInBar(targetId, place);
			var widget = Create(type, out var content);
			var slot = Slot(targetId);
			var container = slot?.Item1 ?? Destination(targetId, ref place);
			// Its own scrolled window is not needed inside another one
			if(widget != content && ScrolledWindowOf(container) != null)
				widget = content;
			var child = Markup.New(Root, "child");
			child.AppendChild(widget);
			Attach(child, targetId, place, slot);
			return content.Id();
		});

		private void CheckNesting(string type)
		{
			var pending = new Stack<string>(new[] { type });
			var seen = new HashSet<string>();
			while(pending.Count > 0) {
				string name = pending.Pop();
				if(name == view.Id)
					throw new EditException("A view cannot be nested in itself");
				if(seen.Add(name) && document.FindView(name) is SteticView nested)
					foreach(var widget in Markup.Widgets(nested.Element).Skip(1))
						pending.Push(widget.Class());
			}
		}

		/// <summary>A new control as the original designer creates it, together with its first contents and with a scrolled window around it if it usually has one.</summary>
		private XmlElement Create(string type, out XmlElement content)
		{
			var description = ControlDescription.For(type, catalog);
			bool isView = document.FindView(type) != null, isOwn = description?.Name == type;
			if(!isView && !isOwn && LibraryDescription(type) is ControlDescription.LibraryVariant variant)
				return CreateFromLibrary(type, variant, out content);
			if(description?.HasSample != true || isView || !isOwn && "Gtk." + EmptySlot.WrappedName(type) != description.Name)
				return content = CreateOther(type, isView);

			var widget = description.NewControl(Root);
			content = Markup.Widgets(widget).First(w => w.Class() == description.Name);
			if(!isOwn) {
				content.SetAttribute("class", type);
				content.SetAttribute("id", ShortName(type) + "1");
			}
			var taken = Ids();
			foreach(var item in Markup.Widgets(widget)) {
				string old = item.Id(), word = WithoutNumber(old), name = NextId(word == old ? old : word + "1", taken);
				taken.Add(name);
				item.SetAttribute("id", name);
				foreach(var text in item.Elements("property").Where(p => p.GetAttribute("translatable") == "yes" && p.InnerText == old))
					text.InnerText = name;
				foreach(var node in item.Elements("node"))
					node.SetAttribute("name", name);
			}
			if(!isOwn) {
				foreach(var name in new[] { "Label", "LabelProp" })
					if(content.Property(name) is XmlElement text)
						text.InnerText = content.Id();
				Imitate(content);
			}
			Finish(content);
			return widget;
		}

		private void Finish(XmlElement content)
		{
			if(Is(content, "Gtk.RadioButton") && LastGroup() is string group) {
				Write(content, "Group", group);
				JoinGroup(content, group);
			}
			if(content.Elements("node").Any() && !Root.Elements("action-group").Any())
				Markup.InsertAfter(Root, Markup.New(Root, "action-group", "name", "Default"), null);
		}

		private ControlDescription.LibraryVariant LibraryDescription(string type) =>
			catalog.Find(type)?.Library is LibraryControl library ? ControlDescription.Find(catalog.LibraryBase(type))?.InLibrary(library) : null;

		/// <summary>A control of a library: what its class of GTK gives and the first values of its own properties.</summary>
		private XmlElement CreateFromLibrary(string type, ControlDescription.LibraryVariant variant, out XmlElement content)
		{
			var widget = variant.NewControl(Root);
			string known = catalog.LibraryBase(type), word = ShortName(known), name = ShortName(type);
			content = Markup.Widgets(widget).First(w => w.Class() == known);
			content.SetAttribute("class", type);
			var taken = Ids();
			foreach(var item in Markup.Widgets(widget)) {
				string old = item.Id(), id = item == content ? UniqueId(name, true, taken) : NextId(WithoutNumber(old) == old ? old : WithoutNumber(old) + "1", taken);
				taken.Add(id);
				item.SetAttribute("id", id);
				foreach(var node in item.Elements("node"))
					node.SetAttribute("name", id);
				// The text is the name of the control or the name of its class
				foreach(var text in item.Elements("property").Where(p => p.GetAttribute("translatable") == "yes"))
					text.InnerText = text.InnerText == old ? id : text.InnerText.Replace(word, name);
			}
			// Otherwise the generated code would create a plain combo box instead of the control and would not compile
			if(content.Value("IsTextCombo") == "True")
				Write(content, "IsTextCombo", "False");
			foreach(var property in catalog.LibraryProperties(type))
				if(content.Property(property.Name) == null && catalog.InitialValue(type, property.Name) is string value)
					Markup.InsertAfter(content, Markup.NewProperty(content, property.Name, value), content.Elements("property").LastOrDefault());
			Finish(content);
			return widget;
		}

		private static string ShortName(string type) => type.Substring(type.LastIndexOf('.') + 1).ToLowerInvariant();

		private string LastGroup() => Markup.Widgets(Root).Where(w => Is(w, "Gtk.RadioButton")).Select(w => w.Value("Group")).LastOrDefault(g => g != null);

		/// <summary>Values that almost all controls of this class have in the project.</summary>
		private void Imitate(XmlElement widget)
		{
			var personal = new[] { "MemberName", "Label", "LabelProp", "Text", "Type", "Icon", "StockId", "Group", "Tooltip", "Visible", "Sensitive", "WidthRequest", "HeightRequest", "NRows", "NColumns", "ShowScrollbars" };
			foreach(var usual in conventions.UsualProperties(widget.Class()).Where(p => !personal.Contains(p.Key)))
				Write(widget, usual.Key, usual.Value);
		}

		/// <summary>A control about which its library says nothing.</summary>
		private XmlElement CreateOther(string type, bool isView)
		{
			string id = UniqueId(ShortName(type), true);
			var widget = Markup.New(Root, "widget", "class", type, "id", id);
			widget.AppendChild(Markup.NewProperty(widget, "MemberName", ""));
			void Set(string name, string value) => Write(widget, name, value);
			Imitate(widget);
			if(catalog.Is(type, "Gtk.CheckButton")) {
				Set("Label", id);
				Set("DrawIndicator", "True");
				Set("UseUnderline", "True");
				if(catalog.Is(type, "Gtk.RadioButton"))
					Set("Group", LastGroup() ?? "group1");
			} else if(catalog.Is(type, "Gtk.Button") && catalog.FindProperty(type, "Label") != null && !isView) {
				Set("Type", "TextOnly");
				Set("Label", id);
				Set("UseUnderline", "True");
			} else if(catalog.Is(type, "Gtk.Label")) {
				Set("LabelProp", id);
			}
			return widget;
		}

		private XmlElement Label(string prefix, string text, string role, ISet<string> taken = null)
		{
			var child = Markup.New(Root, "child");
			var label = Markup.New(Root, "widget", "class", "Gtk.Label", "id", UniqueId(prefix, true, taken));
			label.AppendChild(Markup.NewProperty(label, "MemberName", ""));
			label.AppendChild(Markup.NewProperty(label, "LabelProp", text, true));
			child.AppendChild(label);
			var packing = Markup.New(Root, "packing");
			packing.AppendChild(Markup.NewProperty(packing, "type", role));
			child.AppendChild(packing);
			return child;
		}

		private HashSet<string> Ids() => new HashSet<string>(Root.SelectNodes("descendant-or-self::widget | descendant::action").OfType<XmlElement>().Select(w => w.Id()));

		private string UniqueId(string prefix, bool numbered, ISet<string> taken = null)
		{
			taken = taken ?? Ids();
			if(!numbered && !taken.Contains(prefix))
				return prefix;
			int number = 1;
			while(taken.Contains(prefix + number))
				number++;
			return prefix + number;
		}

		private static string WithoutNumber(string name) => name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

		/// <summary>The name itself if it is free, otherwise with the next free number.</summary>
		private static string NextId(string name, ISet<string> taken)
		{
			string word = WithoutNumber(name);
			int number = word.Length == name.Length ? 0 : int.Parse(name.Substring(word.Length), CultureInfo.InvariantCulture);
			while(taken.Contains(name))
				name = word + ++number;
			return name;
		}

		/// <summary>The container and the empty slot by slot name, null for an ordinary element.</summary>
		private Tuple<XmlElement, EmptySlot> Slot(string id)
		{
			if(!EmptySlot.IsSlot(id))
				return null;
			var container = Find(EmptySlot.ContainerOf(id));
			return Tuple.Create(container, EmptySlot.Of(container).FirstOrDefault(s => s.Id == id) ?? throw new EditException("This slot is already taken"));
		}

		private XmlElement NewEmpty()
		{
			var child = Markup.New(Root, "child");
			child.AppendChild(Markup.New(Root, "placeholder"));
			return child;
		}

		/// <summary>Stetic writes one placeholder per free cell of a table.</summary>
		private void SyncCells(XmlElement table)
		{
			if(!EmptySlot.IsTable(table))
				return;
			var empty = Slots(table).Where(c => c["widget"] == null).ToList();
			int free = EmptySlot.Of(table).Count;
			foreach(var extra in empty.Skip(free))
				Markup.Remove(extra);
			for(int i = empty.Count; i < free; i++)
				Markup.Insert(table, NewEmpty(), table.Elements("child").FirstOrDefault());
		}

		private XmlElement Destination(string targetId, ref Place place)
		{
			var target = Find(targetId);
			if(place == Place.Auto)
				place = target == Root || Accepts(target) ? Place.Inside : Place.After;
			return place == Place.Inside ? Inner(target) : (XmlElement)ChildOf(target).ParentNode;
		}

		/// <summary>The auxiliary viewport of a scrolled window or the alignment of a frame while it is empty.</summary>
		private XmlElement Inner(XmlElement container)
		{
			var inside = Slots(container).FirstOrDefault()?["widget"];
			return inside != null && (Is(container, "Gtk.ScrolledWindow") && Is(inside, "Gtk.Viewport") || Is(container, "Gtk.Frame") && Is(inside, "Gtk.Alignment")) && Slots(inside).All(c => c["widget"] == null) ? inside : container;
		}

		private bool IsScrollable(XmlElement widget) => scrollable.Any(t => Is(widget, t));

		/// <summary>The scrolled window that shows the contents of the container: the container itself or the one around an auxiliary viewport.</summary>
		private XmlElement ScrolledWindowOf(XmlElement container)
		{
			if(Is(container, "Gtk.Viewport") && container.ParentNode?.ParentNode is XmlElement parent && parent.LocalName == "widget")
				container = parent;
			return Is(container, "Gtk.ScrolledWindow") ? container : null;
		}

		private XmlElement NewWidget(string type, string id, string shadow, XmlElement contents)
		{
			var widget = Markup.New(Root, "widget", "class", type, "id", NextId(id, Ids()));
			widget.AppendChild(Markup.NewProperty(widget, "MemberName", ""));
			widget.AppendChild(Markup.NewProperty(widget, "ShadowType", shadow));
			var child = Markup.New(Root, "child");
			child.AppendChild(contents);
			widget.AppendChild(child);
			return widget;
		}

		private XmlElement NewViewport(XmlElement contents) => NewWidget("Gtk.Viewport", "GtkViewport", "None", contents);

		/// <summary>Puts a control into a scrolled window of its own or takes it out.</summary>
		private void ShowScrollbars(XmlElement widget, bool show)
		{
			var child = ChildOf(widget);
			var scroll = ScrolledWindowOf((XmlElement)child.ParentNode);
			Write(widget, "ShowScrollbars", show ? "True" : "False");
			if(show && scroll == null) {
				Replace(child, widget, w => NewWidget("Gtk.ScrolledWindow", "GtkScrolledWindow", "In", IsScrollable(w) ? w : NewViewport(w)));
			} else if(!show && scroll != null && scroll != Root) {
				child.RemoveChild(widget);
				Replace(ChildOf(scroll), scroll, w => widget);
			}
		}

		private static void Replace(XmlElement child, XmlElement old, Func<XmlElement, XmlElement> create)
		{
			child.RemoveChild(old);
			Markup.InsertAfter(child, create(old), null);
		}

		private void Attach(XmlElement child, string targetId, Place place, Tuple<XmlElement, EmptySlot> target = null)
		{
			if(target != null)
				place = Place.Inside;
			var container = target?.Item1 ?? Destination(targetId, ref place);
			if(!Accepts(container))
				throw new EditException(Slots(container).Any(c => c["widget"] != null)
					? "" + container.Id() + " already has contents. Add a box or a table first"
					: container.Id() + " does not accept nested elements");
			var widget = child["widget"];
			var next = place == Place.Inside ? null : ChildOf(Find(targetId));
			if(next != null && Role(next) != null)
				throw new EditException("There is no room next to a label");

			if(ScrolledWindowOf(container) is XmlElement scroll) {
				if(IsScrollable(widget)) {
					// It scrolls itself, so the empty viewport goes away
					if(scroll != container) {
						foreach(var old in Slots(scroll))
							Markup.Remove(old);
						container = scroll;
						target = null;
					}
				} else if(scroll == container) {
					child.RemoveChild(widget);
					if(child["packing"] != null)
						child.RemoveChild(child["packing"]);
					widget = NewViewport(widget);
					child.AppendChild(widget);
				}
			}

			// Without an exact target the first empty slot is used. A new tab is always added at the end
			var slot = target?.Item2;
			if(slot == null && (place == Place.Inside && !Is(container, "Gtk.Notebook") || Is(container, "Gtk.Paned")))
				slot = EmptySlot.Of(container).FirstOrDefault();
			SetPacking(child, container, slot);

			if(slot?.Child != null) {
				var title = Is(container, "Gtk.Notebook") && TabOf(slot.Child) == null ? NewTab(container, child) : null;
				Markup.Insert(container, child, slot.Child);
				Markup.Remove(slot.Child);
				if(title != null)
					Markup.InsertAfter(container, title, child);
			} else if(Is(container, "Gtk.Notebook")) {
				var after = place == Place.Before ? Slots(container).TakeWhile(c => c != next).LastOrDefault() : place == Place.After ? next : null;
				var tab = NewTab(container, child);
				var last = after == null ? null : TabOf(after) ?? after;
				if(place == Place.Inside)
					Markup.Insert(container, child, null);
				else
					Markup.InsertAfter(container, child, last ?? container.ChildNodes.OfType<XmlElement>().LastOrDefault(e => e.LocalName != "child"));
				Markup.InsertAfter(container, tab, child);
			} else if(Is(container, "Gtk.Table")) {
				InsertByName(container, child);
			} else if(place == Place.Before) {
				Markup.Insert(container, child, next);
			} else if(place == Place.After) {
				Markup.InsertAfter(container, child, next);
			} else {
				Markup.Insert(container, child, container.Elements("child").FirstOrDefault(c => c.HasAttribute("internal-child")));
			}
			SyncCells(container);
			Renumber(container);
		}

		/// <summary>A title for a new tab. The page may not be in the view yet, so its names are taken too.</summary>
		private XmlElement NewTab(XmlElement notebook, XmlElement page = null)
		{
			var taken = Ids();
			if(page != null)
				taken.UnionWith(page.SelectNodes("descendant::widget | descendant::action").OfType<XmlElement>().Select(w => w.Id()));
			return Label("label", "page" + (Slots(notebook).Count(c => TabOf(c) != null) + 1), "tab", taken);
		}

		/// <summary>Stetic writes the empty cells of a table first and then its elements by name.</summary>
		private static void InsertByName(XmlElement table, XmlElement child)
		{
			string name = child["widget"].Id();
			Markup.Insert(table, child, table.Elements("child").FirstOrDefault(c => c["widget"] != null && string.Compare(c["widget"].Id(), name, StringComparison.InvariantCulture) > 0));
		}

		private static XmlElement TabOf(XmlElement page) =>
			((XmlElement)page.ParentNode).Elements("child").SkipWhile(c => c != page).Skip(1).FirstOrDefault() is XmlElement next && Role(next) == "tab" ? next : null;

		private void SetPacking(XmlElement child, XmlElement container, EmptySlot slot)
		{
			var old = child["packing"];
			var packing = Markup.New(child, "packing");
			var values = new List<KeyValuePair<string, string>>();
			void Add(string name, string value) => values.Add(new KeyValuePair<string, string>(name, value));

			if(Is(container, "Gtk.ButtonBox")) {
				Add("Expand", "False");
				Add("Fill", "False");
			} else if(Is(container, "Gtk.Box")) {
				Add("Position", "0");
				Add("AutoSize", "True");
			} else if(Is(container, "Gtk.Paned")) {
				if(Slots(container).TakeWhile(c => c != slot?.Child).All(c => c["widget"] == null))
					Add("Resize", "False");
			} else if(Is(container, "Gtk.Table")) {
				var cell = slot?.IsCell == true ? Tuple.Create(slot.Row, slot.Column) : FreeCell(container);
				if(cell.Item1 > 0) {
					Add("TopAttach", cell.Item1.ToString());
					Add("BottomAttach", (cell.Item1 + 1).ToString());
				}
				if(cell.Item2 > 0) {
					Add("LeftAttach", cell.Item2.ToString());
					Add("RightAttach", (cell.Item2 + 1).ToString());
				}
				Add("AutoSize", "True");
			}
			if(old != null)
				child.RemoveChild(old);
			if(values.Count == 0)
				return;
			foreach(var value in values)
				packing.AppendChild(Markup.NewProperty(packing, value.Key, value.Value));
			child.AppendChild(packing);
		}

		#endregion

		#region Table

		private static int Number(XmlElement owner, string name, int other) => int.TryParse(owner?.Value(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : other;

		private static int[] Cell(XmlElement packing) => new[] {
			Number(packing, "TopAttach", 0), Number(packing, "BottomAttach", 1), Number(packing, "LeftAttach", 0), Number(packing, "RightAttach", 1)
		};

		private Tuple<int, int> FreeCell(XmlElement table)
		{
			int rows = Number(table, "NRows", 1), columns = Number(table, "NColumns", 1);
			var cells = Slots(table).Where(c => c["widget"] != null).Select(c => Cell(c["packing"])).ToList();
			for(int row = 0; row < rows; row++)
				for(int column = 0; column < columns; column++)
					if(cells.All(c => row < c[0] || row >= c[1] || column < c[2] || column >= c[3]))
						return Tuple.Create(row, column);
			Write(table, "NRows", (rows + 1).ToString());
			return Tuple.Create(rows, 0);
		}

		private void CheckCell(XmlElement table, XmlElement packing)
		{
			var cell = Cell(packing);
			if(cell[0] >= cell[1] || cell[2] >= cell[3])
				throw new EditException("The end of a cell must be greater than its start");
			if(cell[1] > Number(table, "NRows", 1))
				Write(table, "NRows", cell[1].ToString());
			if(cell[3] > Number(table, "NColumns", 1))
				Write(table, "NColumns", cell[3].ToString());
		}

		/// <summary>Puts a table element into another cell and keeps its size.</summary>
		public void MoveToCell(string id, int row, int column) => Change(() => {
			var child = ChildOf(Find(id));
			if(!Is((XmlElement)child.ParentNode, "Gtk.Table") || row < 0 || column < 0)
				throw new EditException("There is no such cell");
			var cell = Cell(child["packing"]);
			SetCell(child, row, row + cell[1] - cell[0], column, column + cell[3] - cell[2]);
			CheckCell((XmlElement)child.ParentNode, child["packing"]);
			SyncCells((XmlElement)child.ParentNode);
		});

		private void SetCell(XmlElement child, int top, int bottom, int left, int right)
		{
			if(child["packing"] == null)
				Markup.InsertAfter(child, Markup.New(child, "packing"), child["widget"]);
			var packing = child["packing"];
			void Set(string name, int value, int usual)
			{
				if(value != usual)
					Write(packing, name, value.ToString());
				else
					Erase(packing, name);
			}
			Set("TopAttach", top, 0);
			Set("BottomAttach", bottom, 1);
			Set("LeftAttach", left, 0);
			Set("RightAttach", right, 1);
		}

		/// <summary>Inserts an empty row or column and shifts the contents.</summary>
		public void InsertLine(string tableId, bool column, int index) => Change(() => {
			var table = Table(tableId, column, index, 1);
			foreach(var child in Slots(table).Where(c => c["widget"] != null)) {
				var cell = Cell(child["packing"]);
				int start = column ? 2 : 0;
				if(cell[start] >= index)
					cell[start]++;
				if(cell[start + 1] > index)
					cell[start + 1]++;
				SetCell(child, cell[0], cell[1], cell[2], cell[3]);
			}
			string size = column ? "NColumns" : "NRows";
			Write(table, size, (Number(table, size, 1) + 1).ToString());
			SyncCells(table);
		});

		/// <summary>Deletes a row or a column together with its elements.</summary>
		public void DeleteLine(string tableId, bool column, int index) => Change(() => {
			var table = Table(tableId, column, index, 0);
			string size = column ? "NColumns" : "NRows";
			int count = Number(table, size, 1);
			if(count < 2)
				throw new EditException("This is the last row or column");
			RemoveLine(table, column, index);
			SyncCells(table);
		});

		/// <summary>The elements that are only in this row or column are deleted, the wider ones become smaller.</summary>
		private void RemoveLine(XmlElement table, bool column, int index)
		{
			foreach(var child in Slots(table).Where(c => c["widget"] != null)) {
				var cell = Cell(child["packing"]);
				int start = column ? 2 : 0;
				if(cell[start] == index && cell[start + 1] == index + 1) {
					Remove(child);
					continue;
				}
				if(cell[start] > index)
					cell[start]--;
				if(cell[start + 1] > index)
					cell[start + 1]--;
				SetCell(child, cell[0], cell[1], cell[2], cell[3]);
			}
			string size = column ? "NColumns" : "NRows";
			Write(table, size, (Number(table, size, 1) - 1).ToString());
		}

		private XmlElement Table(string id, bool column, int index, int extra)
		{
			var table = Find(id);
			if(!Is(table, "Gtk.Table"))
				throw new EditException(id + " is not a table");
			if(index < 0 || index >= Number(table, column ? "NColumns" : "NRows", 1) + extra)
				throw new EditException("There is no such row or column");
			return table;
		}

		#endregion

		#region Order and deletion

		private void Renumber(XmlElement container)
		{
			var slots = Slots(container);
			bool box = Is(container, "Gtk.Box");
			if(!box && !Is(container, "Gtk.Notebook"))
				return;
			for(int i = 0; i < slots.Count; i++) {
				if(slots[i]["widget"] == null || Number(slots[i]["packing"], "Position", 0) == i)
					continue;
				if(slots[i]["packing"] == null)
					Markup.InsertAfter(slots[i], Markup.New(container, "packing"), slots[i]["widget"]);
				Write(slots[i]["packing"], "Position", i.ToString());
			}
			if(Is(container, "Gtk.ButtonBox") && container.Property("Size") != null)
				Write(container, "Size", slots.Count.ToString());
		}

		private void MoveTo(XmlElement child, int position)
		{
			var container = (XmlElement)child.ParentNode;
			if(!Is(container, "Gtk.Box") && !Is(container, "Gtk.Notebook") || Role(child) != null)
				throw new EditException("The order can be changed only in a box or a notebook");
			var slots = Slots(container);
			int old = slots.IndexOf(child);
			position = Math.Min(position, slots.Count - 1);
			if(old == position)
				return;
			var tab = Is(container, "Gtk.Notebook") ? TabOf(child) : null;
			var neighbour = slots[position];
			var shown = Is(container, "Gtk.Notebook") ? slots.ElementAtOrDefault(Number(container, "CurrentPage", -1)) : null;
			if(tab != null)
				Markup.Remove(tab);
			Markup.Remove(child);
			if(position < old)
				Markup.Insert(container, child, neighbour);
			else
				Markup.InsertAfter(container, child, Is(container, "Gtk.Notebook") ? TabOf(neighbour) ?? neighbour : neighbour);
			if(tab != null)
				Markup.InsertAfter(container, tab, child);
			// The page that was open stays open
			if(shown != null)
				Write(container, "CurrentPage", Slots(container).IndexOf(shown).ToString(CultureInfo.InvariantCulture));
			Renumber(container);
		}

		/// <summary>Shifts an element among its siblings.</summary>
		public string MoveBy(string id, int delta) => Change(() => {
			if(BarItem.IsItem(id))
				return MoveItemBy(id, delta);
			var child = ChildOf(Find(id));
			MoveTo(child, Math.Max(0, Slots((XmlElement)child.ParentNode).IndexOf(child) + delta));
			return id;
		});

		public string Move(string id, string targetId, Place place = Place.Auto) => Change(() => {
			if(BarItem.IsItem(id))
				return MoveItem(id, targetId, place);
			CheckNotInBar(targetId, place);
			var widget = Find(id);
			var slot = Slot(targetId);
			if(Markup.Widgets(widget).Any(w => w.Id() == (slot?.Item1.Id() ?? targetId)))
				throw new EditException("An element cannot be moved inside itself");
			var child = ChildOf(widget);
			if(slot != null && slot.Item1 == child.ParentNode && slot.Item2.IsCell) {
				MoveInTable(child, slot.Item2);
				return id;
			}
			var destination = slot?.Item1 ?? Destination(targetId, ref place);
			if(slot == null && destination == child.ParentNode && place != Place.Inside && Role(child) == null && (Is(destination, "Gtk.Box") || Is(destination, "Gtk.Notebook"))) {
				var slots = Slots(destination);
				int from = slots.IndexOf(child), to = slots.IndexOf(ChildOf(Find(targetId)));
				if(to >= 0) {
					MoveTo(child, place == Place.Before ? (to > from ? to - 1 : to) : (to > from ? to : to + 1));
					return id;
				}
			}
			if(slot == null && destination == child.ParentNode && (Is(destination, "Gtk.Table") || place == Place.Inside))
				return id;
			child = Whole(child);
			widget = child["widget"];
			Detach(child);
			var moved = Markup.New(Root, "child");
			moved.AppendChild(widget);
			Attach(moved, targetId, place, slot);
			return id;
		});

		/// <summary>The size is kept if all the required cells are free in the new place.</summary>
		private void MoveInTable(XmlElement child, EmptySlot slot)
		{
			var table = (XmlElement)child.ParentNode;
			var cell = Cell(child["packing"]);
			int height = cell[1] - cell[0], width = cell[3] - cell[2];
			var free = new HashSet<Tuple<int, int>>(EmptySlot.Of(table).Select(s => Tuple.Create(s.Row, s.Column))
				.Concat(from row in Enumerable.Range(cell[0], height) from column in Enumerable.Range(cell[2], width) select Tuple.Create(row, column)));
			bool fits = (from row in Enumerable.Range(slot.Row, height) from column in Enumerable.Range(slot.Column, width) select Tuple.Create(row, column)).All(free.Contains);
			SetCell(child, slot.Row, slot.Row + (fits ? height : 1), slot.Column, slot.Column + (fits ? width : 1));
			SyncCells(table);
		}

		/// <summary>The element to take out: a control with its own scrolled window goes together with it.</summary>
		private XmlElement Whole(XmlElement child)
		{
			if(child["widget"].Value("ShowScrollbars") == "True" && ScrolledWindowOf((XmlElement)child.ParentNode) is XmlElement scroll && scroll != Root)
				return ChildOf(scroll);
			return child;
		}

		/// <summary>Takes an element out. An empty place stays where it was, except in containers without empty places.</summary>
		private void Detach(XmlElement child)
		{
			var container = (XmlElement)child.ParentNode;
			if(Role(child) == "tab")
				throw new EditException("A tab label is deleted together with its page");
			if(Role(child) == "label_item" || Is(container, "Gtk.Table") || Is(container, "Gtk.ButtonBox") || Is(container, "Gtk.Fixed") || !EmptySlot.IsContainer(container) && container != Root) {
				Markup.Remove(child);
				SyncCells(container);
			} else {
				var empty = NewEmpty();
				if(Is(container, "Gtk.ScrolledWindow")) {
					empty = Markup.New(Root, "child");
					empty.AppendChild(NewViewport(Markup.New(Root, "placeholder")));
				}
				Markup.Insert(container, empty, child);
				Markup.Remove(child);
			}
			Renumber(container);
		}

		/// <summary>Deletes an element, and the labels no longer point at it.</summary>
		private void Remove(XmlElement child)
		{
			var removed = new HashSet<string>(Markup.Widgets(child["widget"]).Select(w => w.Id()));
			var groups = Markup.Widgets(child["widget"]).Where(w => Is(w, "Gtk.RadioButton") && w.Value("Active") == "True").Select(w => w.Value("Group")).ToList();
			Detach(child);
			foreach(var next in groups.Select(g => Markup.Widgets(Root).FirstOrDefault(w => Is(w, "Gtk.RadioButton") && w.Value("Group") == g)).Where(w => w != null))
				Write(next, "Active", "True");
			foreach(var label in Markup.Widgets(Root).Where(w => w.Value("MnemonicWidget") is string target && removed.Contains(target)))
				Erase(label, "MnemonicWidget");
		}

		/// <summary>Adds an empty slot next to a box element or another empty slot.</summary>
		public string InsertEmpty(string targetId, bool after) => Change(() => {
			var slot = Slot(targetId);
			var container = slot?.Item1 ?? (XmlElement)ChildOf(Find(targetId)).ParentNode;
			bool isBook = Is(container, "Gtk.Notebook");
			if(!Is(container, "Gtk.Box") && !isBook)
				throw new EditException("An empty slot can be added only to a box or a notebook. Add a row or a column to a table instead");
			var neighbour = slot == null ? ChildOf(Find(targetId)) : slot.Item2.Child;
			var empty = NewEmpty();
			if(isBook) {
				var title = NewTab(container);
				if(neighbour == null || !after)
					Markup.Insert(container, empty, neighbour ?? container.Elements("child").FirstOrDefault());
				else
					Markup.InsertAfter(container, empty, TabOf(neighbour) ?? neighbour);
				Markup.InsertAfter(container, title, empty);
				Write(container, "CurrentPage", Slots(container).IndexOf(empty).ToString(CultureInfo.InvariantCulture));
			} else if(neighbour == null) {
				// A box without children is already shown with one slot
				Markup.Insert(container, NewEmpty(), container.Elements("child").FirstOrDefault());
				Markup.Insert(container, empty, container.Elements("child").FirstOrDefault());
			} else if(after) {
				Markup.InsertAfter(container, empty, neighbour);
			} else {
				Markup.Insert(container, empty, neighbour);
			}
			Renumber(container);
			return EmptySlot.Of(container).First(s => s.Child == empty).Id;
		});

		private void DeleteEmpty(Tuple<XmlElement, EmptySlot> slot)
		{
			if(slot.Item2.IsCell)
				throw new EditException("A table cell can be removed only together with its row or column");
			if(Is(slot.Item1, "Gtk.Paned"))
				throw new EditException("The place of a paned container cannot be deleted");
			// Without its last place the container goes too, as in Stetic
			if(!Is(slot.Item1, "Gtk.Notebook") && (slot.Item2.Child == null || Slots(slot.Item1).Count == 1)) {
				var container = ScrolledWindowOf(slot.Item1) ?? slot.Item1;
				if(container == Root || container.ParentNode is XmlElement place && place.HasAttribute("internal-child"))
					throw new EditException("The view needs at least one place");
				Remove(ChildOf(container));
				return;
			}
			if(slot.Item2.Child == null)
				throw new EditException("The container is empty. Delete it as a whole or add contents");
			if(Is(slot.Item1, "Gtk.Notebook") && TabOf(slot.Item2.Child) is XmlElement tab)
				Markup.Remove(tab);
			Markup.Remove(slot.Item2.Child);
			if(Is(slot.Item1, "Gtk.Notebook") && Number(slot.Item1, "CurrentPage", 0) >= Slots(slot.Item1).Count)
				Write(slot.Item1, "CurrentPage", Math.Max(0, Slots(slot.Item1).Count - 1).ToString(CultureInfo.InvariantCulture));
			Renumber(slot.Item1);
		}

		public void Delete(string id) => Change(() => {
			if(BarItem.IsItem(id)) {
				DeleteItem(id);
				return;
			}
			if(Slot(id) is Tuple<XmlElement, EmptySlot> slot) {
				DeleteEmpty(slot);
				return;
			}
			Remove(Whole(ChildOf(Find(id))));
		});

		public string Copy(string id)
		{
			var widget = Find(id);
			ChildOf(widget);
			return widget.OuterXml;
		}

		/// <summary>Pastes a copied element. Names already taken are replaced with free ones.</summary>
		public string Paste(string markup, string targetId, Place place = Place.Auto) => Change(() => {
			if(place == Place.Auto && BarAt(targetId) is XmlElement bar) {
				targetId = bar.Id();
				place = Place.After;
			}
			var source = new XmlDocument { PreserveWhitespace = true };
			try {
				source.LoadXml(markup);
			} catch(XmlException) {
				throw new EditException("The clipboard does not contain a Stetic element");
			}
			if(source.DocumentElement.LocalName != "widget" || source.DocumentElement.Id().Length == 0)
				throw new EditException("The clipboard does not contain a Stetic element");
			var widget = (XmlElement)Root.OwnerDocument.ImportNode(source.DocumentElement, true);
			var widgets = Markup.Widgets(widget).ToList();
			foreach(var type in widgets.Select(w => w.Class()).Distinct())
				CheckNesting(type);
			var taken = Ids();
			var names = new Dictionary<string, string>();
			foreach(var item in widgets) {
				string old = item.Id(), name = taken.Contains(old) ? UniqueId(WithoutNumber(old), true, taken) : old;
				taken.Add(name);
				names[old] = name;
				item.SetAttribute("id", name);
			}
			foreach(var item in widgets.Where(w => w.Property("MnemonicWidget") != null)) {
				if(names.TryGetValue(item.Value("MnemonicWidget"), out var target))
					item.Property("MnemonicWidget").InnerText = target;
				else if(!taken.Contains(item.Value("MnemonicWidget")))
					Erase(item, "MnemonicWidget");
			}
			var child = Markup.New(Root, "child");
			child.AppendChild(widget);
			Attach(child, targetId, place, Slot(targetId));
			return widget.Id();
		});

		#endregion
	}
}

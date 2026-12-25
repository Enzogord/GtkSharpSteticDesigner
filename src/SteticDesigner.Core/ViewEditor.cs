using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace SteticDesigner.Core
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
	public sealed class ViewEditor
	{
		private static readonly string[] singleChild = { "Gtk.Frame", "Gtk.Alignment", "Gtk.ScrolledWindow", "Gtk.Viewport", "Gtk.Expander", "Gtk.EventBox", "Gtk.Bin" };
		private static readonly string[] scrollable = { "Gtk.TreeView", "Gtk.TextView", "Gtk.IconView", "Gtk.Viewport", "Gtk.Layout" };

		/// <summary>The renderer does not draw larger pictures.</summary>
		public const int MaxDesignSize = 8000;
		/// <summary>MonoDevelop created a new box with this many slots.</summary>
		private const int NewBoxSlots = 3;

		private readonly SteticView view;
		private readonly SteticDocument document;
		private readonly TypeCatalog catalog;
		private readonly Conventions conventions;
		private readonly Stack<string> undo = new Stack<string>();
		private readonly Stack<string> redo = new Stack<string>();

		public ViewEditor(SteticDocument document, SteticView view, TypeCatalog catalog, Conventions conventions)
		{
			this.document = document;
			this.view = view;
			this.catalog = catalog;
			this.conventions = conventions;
		}

		/// <summary>The same view in a re-read file; the edit history is kept.</summary>
		public ViewEditor(ViewEditor previous, SteticDocument document, SteticView view, TypeCatalog catalog, Conventions conventions) : this(document, view, catalog, conventions)
		{
			undo = previous.undo;
			redo = previous.redo;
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
		}

		private T Change<T>(Func<T> edit)
		{
			string before = Root.OuterXml;
			var problemsBefore = Problems();
			try {
				T result = edit();
				if(Root.OuterXml == before)
					return result;
				var problem = Problems().Except(problemsBefore).FirstOrDefault();
				if(problem != null)
					throw new EditException(problem);
				if(IsHeld)
					throw new EditHeldException();
				undo.Push(before);
				redo.Clear();
				return result;
			} catch {
				if(Root.OuterXml != before)
					view.Replace(before);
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

		public XmlElement Find(string id) => Markup.Widgets(Root).FirstOrDefault(w => w.Id() == id) ?? throw new EditException("There is no element " + id);

		#region Properties and events

		public void SetProperty(string id, string name, string value) => Change(() => {
			var widget = Find(id);
			if(name == "MnemonicWidget" && Markup.Widgets(Root).All(w => w.Id() != value))
				throw new EditException("There is no element " + value);
			bool button = catalog.Is(widget.Class(), "Gtk.Button") && !catalog.Is(widget.Class(), "Gtk.CheckButton");
			if(button && name == "Type") {
				ButtonKind(widget, value);
				return;
			}
			Write(widget, name, value);
			if(name == "NRows" || name == "NColumns")
				SyncCells(widget);
			if(button && name == "Icon" && widget.Value("Type") != "TextAndIcon")
				ButtonKind(widget, "TextAndIcon");
			if(button && name == "StockId" && widget.Value("Type") != "StockItem")
				ButtonKind(widget, "StockItem");
		});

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
			if(kind == "Custom" && widget.Value("Type") != "Custom")
				throw new EditException("A button with custom contents cannot be created");
			Write(widget, "Type", kind);
			if(kind == "StockItem") {
				Write(widget, "UseStock", "True");
				if(widget.Value("StockId") == null)
					Write(widget, "StockId", "gtk-ok");
				Erase(widget, "Label", "Icon");
				return;
			}
			Erase(widget, "UseStock", "StockId", "label");
			if(widget.Property("Label") == null)
				Write(widget, "Label", widget.Id());
			if(kind == "TextOnly")
				Erase(widget, "Icon");
		}

		/// <summary>Removes the property from the markup; the control keeps its own value.</summary>
		public void ResetProperty(string id, string name) => Change(() => {
			var widget = Find(id);
			Erase(widget, name);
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
			Write(packing, name, value);
			if(name.EndsWith("Attach")) {
				CheckCell(parent, packing);
				SyncCells(parent);
			}
			if(name == "XOptions" || name == "YOptions")
				SyncOptions(packing, name.Substring(0, 1));
			// Stetic chooses the packing itself while AutoSize is on
			if(packing.Property("AutoSize") != null && (name == "Expand" || name == "Fill" || name.EndsWith("Options")))
				Write(packing, "AutoSize", "False");
		});

		public void ResetPacking(string id, string name) => Change(() => {
			if(name == "Position")
				throw new EditException("The position can only be changed");
			if(ChildOf(Find(id))["packing"] is XmlElement packing) {
				Erase(packing, name);
				if(name == "XOptions" || name == "YOptions")
					SyncOptions(packing, name.Substring(0, 1));
				if(name.EndsWith("Attach")) {
					CheckCell((XmlElement)packing.ParentNode.ParentNode, packing);
					SyncCells((XmlElement)packing.ParentNode.ParentNode);
				}
			}
		});

		private static void SyncOptions(XmlElement packing, string axis)
		{
			string options = packing.Value(axis + "Options") ?? "Expand, Fill";
			foreach(var flag in new[] { "Expand", "Fill", "Shrink" })
				if(packing.Property(axis + flag) is XmlElement property)
					property.InnerText = options.Split(',', '|').Any(o => o.Trim() == flag) ? "True" : "False";
		}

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
				signal.SetAttribute("handler", handler);
			}
		});

		public void Rename(string id, string name) => Change(() => {
			var widget = Find(id);
			if(widget == Root)
				throw new EditException("The name of the view itself cannot be changed here: the class has to be renamed with it");
			if(name == id)
				return;
			CheckIdentifier(name);
			if(Ids().Contains(name))
				throw new EditException("The name " + name + " is already taken");
			widget.SetAttribute("id", name);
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

		private void Write(XmlElement owner, string name, string value)
		{
			var property = owner.Property(name);
			if(property == null) {
				property = Markup.NewProperty(owner, name, value, owner.LocalName == "widget" && conventions.IsTranslatable(name));
				var before = conventions.PropertyBefore(owner, name);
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
			if(!type.StartsWith("Gtk.") && !type.StartsWith("Sample.Widgets.") && !conventions.HasChildren(type) || document.FindView(type) != null)
				return false;
			if(new[] { "Gtk.Box", "Gtk.Table", "Gtk.Notebook", "Gtk.Fixed" }.Any(t => Is(container, t)))
				return true;
			int count = Slots(container).Count(c => c["widget"] != null);
			if(Is(container, "Gtk.Paned"))
				return count < 2;
			bool single = singleChild.Contains(catalog.GtkBase(type)) || container == Root && Is(container, "Gtk.Window") && !Is(container, "Gtk.Dialog");
			return single && count == 0;
		}

		/// <summary>Adds a control inside the target or next to it and returns its name.</summary>
		public string Add(string type, string targetId, Place place = Place.Auto) => Change(() => {
			if(catalog.Find(type) == null && document.FindView(type) == null)
				throw new EditException("Class " + type + " was not found in the project libraries");
			if(catalog.Find(type) != null && !catalog.Is(type, "Gtk.Widget") || catalog.Is(type, "Gtk.Window"))
				throw new EditException(type + " cannot be placed inside a view");
			CheckNesting(type);
			var widget = Create(type);
			var content = widget;
			var slot = Slot(targetId);
			if(scrollable.Any(t => t != "Gtk.Viewport" && catalog.Is(type, t)) && !Is(slot?.Item1 ?? Destination(targetId, ref place), "Gtk.ScrolledWindow")) {
				widget = Markup.New(Root, "widget", "class", "Gtk.ScrolledWindow", "id", UniqueId("GtkScrolledWindow", false));
				widget.AppendChild(Markup.NewProperty(widget, "MemberName", ""));
				widget.AppendChild(Markup.NewProperty(widget, "ShadowType", "In"));
				var inner = Markup.New(widget, "child");
				inner.AppendChild(content);
				widget.AppendChild(inner);
			}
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

		private XmlElement Create(string type)
		{
			string id = UniqueId(type.Substring(type.LastIndexOf('.') + 1).ToLowerInvariant(), true);
			var widget = Markup.New(Root, "widget", "class", type, "id", id);
			widget.AppendChild(Markup.NewProperty(widget, "MemberName", ""));
			void Set(string name, string value) => Write(widget, name, value);

			var personal = new[] { "MemberName", "Label", "LabelProp", "Text", "Type", "Icon", "StockId", "Group", "Tooltip", "Visible", "Sensitive", "WidthRequest", "HeightRequest", "NRows", "NColumns" };
			foreach(var usual in conventions.UsualProperties(type).Where(p => !personal.Contains(p.Key)))
				Set(usual.Key, usual.Value);
			if(catalog.Is(type, "Gtk.CheckButton")) {
				Set("Label", id);
				Set("DrawIndicator", "True");
				Set("UseUnderline", "True");
				if(catalog.Is(type, "Gtk.RadioButton"))
					Set("Group", Markup.Widgets(Root).Where(w => catalog.Is(w.Class(), "Gtk.RadioButton")).Select(w => w.Value("Group")).LastOrDefault(g => g != null) ?? "group1");
			} else if(catalog.Is(type, "Gtk.Button") && catalog.FindProperty(type, "Label") != null && document.FindView(type) == null) {
				Set("Type", "TextOnly");
				Set("Label", id);
				Set("UseUnderline", "True");
			} else if(catalog.Is(type, "Gtk.Label")) {
				Set("LabelProp", id);
			} else if(catalog.Is(type, "Gtk.Table")) {
				Set("NRows", "2");
				Set("NColumns", "2");
				Set("RowSpacing", "6");
				Set("ColumnSpacing", "6");
				SyncCells(widget);
			} else if(type == "Gtk.VBox" || type == "Gtk.HBox" || type == "Sample.Widgets.xVBox" || type == "Sample.Widgets.xHBox") {
				Set("Spacing", "6");
				for(int i = 0; i < NewBoxSlots; i++)
					widget.AppendChild(NewEmpty());
			} else if(type == "Gtk.Frame" || type == "Gtk.Expander") {
				var label = Label("GtkLabel", id, "label_item");
				widget.AppendChild(label);
			}
			return widget;
		}

		private XmlElement Label(string prefix, string text, string role)
		{
			var child = Markup.New(Root, "child");
			var label = Markup.New(Root, "widget", "class", "Gtk.Label", "id", UniqueId(prefix, true));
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
			return place == Place.Inside ? target : (XmlElement)ChildOf(target).ParentNode;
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

			if(Is(container, "Gtk.ScrolledWindow") && !scrollable.Any(t => Is(widget, t))) {
				var viewport = Markup.New(Root, "widget", "class", "Gtk.Viewport", "id", UniqueId("GtkViewport", false));
				viewport.AppendChild(Markup.NewProperty(viewport, "MemberName", ""));
				viewport.AppendChild(Markup.NewProperty(viewport, "ShadowType", "None"));
				child.RemoveChild(widget);
				if(child["packing"] != null)
					child.RemoveChild(child["packing"]);
				var inner = child;
				inner.AppendChild(widget);
				viewport.AppendChild(inner);
				child = Markup.New(Root, "child");
				child.AppendChild(viewport);
				widget = viewport;
			}

			// Without an exact target the first empty slot is used. A new tab is always added at the end
			var slot = target?.Item2;
			if(slot == null && (place == Place.Inside && !Is(container, "Gtk.Notebook") || Is(container, "Gtk.Paned")))
				slot = EmptySlot.Of(container).FirstOrDefault();
			SetPacking(child, container, slot);

			if(slot?.Child != null) {
				var title = Is(container, "Gtk.Notebook") && TabOf(slot.Child) == null ? Label("label", widget.Id(), "tab") : null;
				Markup.Insert(container, child, slot.Child);
				Markup.Remove(slot.Child);
				if(title != null)
					Markup.InsertAfter(container, title, child);
			} else if(Is(container, "Gtk.Notebook")) {
				var after = place == Place.Before ? Slots(container).TakeWhile(c => c != next).LastOrDefault() : place == Place.After ? next : null;
				var tab = Label("label", widget.Id(), "tab");
				var last = after == null ? null : TabOf(after) ?? after;
				if(place == Place.Inside)
					Markup.Insert(container, child, null);
				else
					Markup.InsertAfter(container, child, last ?? container.ChildNodes.OfType<XmlElement>().LastOrDefault(e => e.LocalName != "child"));
				Markup.InsertAfter(container, tab, child);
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

		private static XmlElement TabOf(XmlElement page) =>
			((XmlElement)page.ParentNode).Elements("child").SkipWhile(c => c != page).Skip(1).FirstOrDefault() is XmlElement next && Role(next) == "tab" ? next : null;

		private void SetPacking(XmlElement child, XmlElement container, EmptySlot slot)
		{
			var old = child["packing"];
			var type = child["widget"].Class();
			var packing = Markup.New(child, "packing");
			var values = new List<KeyValuePair<string, string>>();
			void Add(string name, string value) => values.Add(new KeyValuePair<string, string>(name, value));

			if(Is(container, "Gtk.Box")) {
				Add("Position", "0");
				if(old?.Property("Expand") != null || old?.Property("AutoSize") != null && old.Property("XOptions") == null) {
					values.AddRange(old.Elements("property").Where(p => !Conventions.IsCoordinate(p.GetAttribute("name"))).Select(p => new KeyValuePair<string, string>(p.GetAttribute("name"), p.InnerText)));
				} else if(Is(container, "Gtk.ButtonBox")) {
					Add("Expand", "False");
					Add("Fill", "False");
				} else if(conventions.UsualPacking(type, container.Class()) is IReadOnlyList<KeyValuePair<string, string>> usual) {
					values.AddRange(usual);
				} else {
					Add("AutoSize", "True");
					if(!catalog.Is(type, "Gtk.Container") || catalog.Is(type, "Gtk.Button")) {
						Add("Expand", "False");
						Add("Fill", "False");
					}
				}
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
				foreach(var pair in conventions.UsualPacking(type, container.Class()) ?? new[] {
					"AutoSize=True", "XOptions=Fill", "YOptions=Fill", "XExpand=False", "XFill=True", "XShrink=False", "YExpand=False", "YFill=True", "YShrink=False"
				}.Select(p => new KeyValuePair<string, string>(p.Split('=')[0], p.Split('=')[1])).ToList())
					values.Add(pair);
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

		/// <summary>Deletes an empty row or column.</summary>
		public void DeleteLine(string tableId, bool column, int index) => Change(() => {
			var table = Table(tableId, column, index, 0);
			string size = column ? "NColumns" : "NRows";
			int count = Number(table, size, 1);
			if(count < 2)
				throw new EditException("This is the last row or column");
			foreach(var child in Slots(table).Where(c => c["widget"] != null)) {
				var cell = Cell(child["packing"]);
				int start = column ? 2 : 0;
				if(cell[start] == index && cell[start + 1] == index + 1)
					throw new EditException("First move this element away: " + child["widget"].Id());
				if(cell[start] > index)
					cell[start]--;
				if(cell[start + 1] > index)
					cell[start + 1]--;
				SetCell(child, cell[0], cell[1], cell[2], cell[3]);
			}
			Write(table, size, (count - 1).ToString());
			SyncCells(table);
		});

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
			if(tab != null)
				Markup.Remove(tab);
			Markup.Remove(child);
			if(position < old)
				Markup.Insert(container, child, neighbour);
			else
				Markup.InsertAfter(container, child, Is(container, "Gtk.Notebook") ? TabOf(neighbour) ?? neighbour : neighbour);
			if(tab != null)
				Markup.InsertAfter(container, tab, child);
			Renumber(container);
		}

		/// <summary>Shifts an element among its siblings.</summary>
		public void MoveBy(string id, int delta) => Change(() => {
			var child = ChildOf(Find(id));
			MoveTo(child, Math.Max(0, Slots((XmlElement)child.ParentNode).IndexOf(child) + delta));
		});

		public string Move(string id, string targetId, Place place = Place.Auto) => Change(() => {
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
			Detach(child);
			var moved = Markup.New(Root, "child");
			if(child["packing"] is XmlElement packing && Role(child) == null)
				moved.AppendChild(packing);
			moved.PrependChild(widget);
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

		/// <summary>Takes an element out together with what is useless without it: its tab or an auxiliary viewport.</summary>
		private void Detach(XmlElement child)
		{
			var container = (XmlElement)child.ParentNode;
			if(Role(child) == "tab")
				throw new EditException("A tab label is deleted together with its page");
			if(Is(container, "Gtk.Notebook") && TabOf(child) is XmlElement tab)
				Markup.Remove(tab);
			Markup.Remove(child);
			if(container.Class() == "Gtk.Viewport" && container != Root && container.ParentNode.ParentNode is XmlElement scroll && Is(scroll, "Gtk.ScrolledWindow"))
				Markup.Remove((XmlElement)container.ParentNode);
			SyncCells(container);
			Renumber(container);
		}

		/// <summary>Adds an empty slot next to a box element or another empty slot.</summary>
		public string InsertEmpty(string targetId, bool after) => Change(() => {
			var slot = Slot(targetId);
			var container = slot?.Item1 ?? (XmlElement)ChildOf(Find(targetId)).ParentNode;
			if(!Is(container, "Gtk.Box"))
				throw new EditException("An empty slot can be added only to a box. Add a row or a column to a table instead");
			var neighbour = slot == null ? ChildOf(Find(targetId)) : slot.Item2.Child;
			var empty = NewEmpty();
			if(neighbour == null) {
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
			if(slot.Item2.Child == null)
				throw new EditException("The container is empty. Delete it as a whole or add contents");
			if(Is(slot.Item1, "Gtk.Notebook") && TabOf(slot.Item2.Child) is XmlElement tab)
				Markup.Remove(tab);
			Markup.Remove(slot.Item2.Child);
			Renumber(slot.Item1);
		}

		public void Delete(string id) => Change(() => {
			if(Slot(id) is Tuple<XmlElement, EmptySlot> slot) {
				DeleteEmpty(slot);
				return;
			}
			var child = ChildOf(Find(id));
			var removed = new HashSet<string>(Markup.Widgets(child["widget"]).Select(w => w.Id()));
			Detach(child);
			foreach(var label in Markup.Widgets(Root).Where(w => w.Value("MnemonicWidget") is string target && removed.Contains(target)))
				Erase(label, "MnemonicWidget");
		});

		public string Copy(string id)
		{
			var widget = Find(id);
			ChildOf(widget);
			return widget.OuterXml;
		}

		/// <summary>Pastes a copied element. Names already taken are replaced with free ones.</summary>
		public string Paste(string markup, string targetId, Place place = Place.Auto) => Change(() => {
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
				string old = item.Id(), name = taken.Contains(old) ? UniqueId(old.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), true, taken) : old;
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	public sealed class GenerationException : Exception
	{
		public GenerationException(string message) : base(message) { }
	}

	public sealed class GeneratedView
	{
		public string Code;
		public IReadOnlyList<string> Warnings;
	}

	/// <summary>
	/// Generates the code of a class from its markup. Statement order and variable numbering
	/// follow Stetic from MonoDevelop; OriginalConformanceTests compares the results.
	/// </summary>
	public sealed class ViewCodeGenerator
	{
		private const string UiManager = "UIManager";

		/// <summary>Properties that Stetic writes before Name.</summary>
		private static readonly HashSet<string> beforeName = new HashSet<string> {
			"MemberName", "WidthRequest", "HeightRequest", "Visible", "Sensitive", "Tooltip", "CanDefault", "InWindow", "HasDefault",
			"CanFocus", "Events", "ExtensionEvents", "IsScrollable", "ShowScrollbars", "GeneratePublic"
		};

		/// <summary>Properties that are handled separately or are needed only by the designer.</summary>
		private static readonly HashSet<string> notAssigned = new HashSet<string> {
			"MemberName", "Visible", "HasDefault", "Tooltip", "MnemonicWidget", "GeneratePublic", "ShowScrollbars", "InWindow", "IsScrollable", "UIManagerName"
		};

		private static readonly HashSet<string> buttonSpecial = new HashSet<string> { "Label", "Type", "Icon", "StockId", "ResponseId" };
		private static readonly HashSet<string> adjustment = new HashSet<string> { "Lower", "Upper", "PageIncrement", "PageSize", "StepIncrement" };
		/// <summary>They have no constructor without arguments.</summary>
		private static readonly HashSet<string> createdWithNull = new HashSet<string> { "Gtk.HScale", "Gtk.VScale", "Gtk.HScrollbar", "Gtk.VScrollbar", "Gtk.Expander" };

		/// <summary>Constructor arguments: property, type, default value.</summary>
		private static readonly Dictionary<string, string[][]> constructors = new Dictionary<string, string[][]> {
			["Gtk.Table"] = new[] { new[] { "NRows", "System.UInt32", "1" }, new[] { "NColumns", "System.UInt32", "1" }, new[] { "Homogeneous", "System.Boolean", "False" } },
			["Gtk.SpinButton"] = range,
			["Gtk.Arrow"] = new[] { new[] { "ArrowType", "Gtk.ArrowType", "Right" }, new[] { "ShadowType", "Gtk.ShadowType", "Out" } },
			["Gtk.Alignment"] = new[] { new[] { "Xalign", "System.Single", "0.5" }, new[] { "Yalign", "System.Single", "0.5" }, new[] { "Xscale", "System.Single", "1" }, new[] { "Yscale", "System.Single", "1" } },
			["Gtk.RadioButton"] = new[] { new[] { "Label", "System.String", "" } },
			["Gtk.FileChooserButton"] = new[] { new[] { "Title", "System.String", "Select a File" }, new[] { "Action", "Gtk.FileChooserAction", "Open" } },
			["Gtk.FileChooserWidget"] = new[] { new[] { "Action", "Gtk.FileChooserAction", "Open" } }
		};

		private static string[][] range => new[] { new[] { "Lower", "System.Double", "0" }, new[] { "Upper", "System.Double", "100" }, new[] { "StepIncrement", "System.Double", "1" } };

		private readonly TypeCatalog catalog;
		private readonly XmlElement root;
		private readonly string rootName;
		private readonly string indent;
		private readonly StringBuilder fields = new StringBuilder();
		private readonly StringBuilder body = new StringBuilder();
		private readonly List<string> warnings = new List<string>();
		private readonly List<Action> post = new List<Action>();
		private readonly Dictionary<string, string> expressions = new Dictionary<string, string>();
		private readonly Dictionary<string, string> radioGroups = new Dictionary<string, string>();
		private string tooltips;
		private int lastId, includedGroups;
		private readonly HashSet<string> sharedGroups = new HashSet<string>();

		private ViewCodeGenerator(XmlElement root, TypeCatalog catalog)
		{
			this.root = root;
			this.catalog = catalog;
			rootName = root.GetAttribute(IsGroup ? "name" : "id");
			indent = rootName.Contains(".") ? "\t\t\t" : "\t\t";
		}

		/// <summary>Accepts a view and also a group of actions that is shared by the views of the project.</summary>
		public static GeneratedView Generate(XmlElement view, TypeCatalog catalog) => new ViewCodeGenerator(view, catalog).Run();

		private bool IsGroup => root.LocalName == "action-group";

		private GeneratedView Run()
		{
			if(IsGroup) {
				Comment("Action group " + rootName);
				var actions = SteticDocument.Children(root, "action").ToList();
				foreach(var action in actions)
					CreateAction(action, "this");
				foreach(var action in actions)
					Attach(action, ActionType(action));
				return new GeneratedView { Code = Wrap(), Warnings = warnings };
			}
			if(HasActions)
				Field("Gtk.UIManager", UiManager);
			Statement("global::Stetic.Gui.Initialize(this)");
			Comment("Widget " + rootName);
			Build(root, "this");
			foreach(var action in post)
				action();
			Signals(root);
			return new GeneratedView { Code = Wrap(), Warnings = warnings };
		}

		private string Wrap()
		{
			int dot = rootName.LastIndexOf('.');
			string outer = indent.Substring(2);
			string inner = outer + "\t";
			string type = outer + (Value(root, "GeneratePublic") == "False" ? "internal" : "public") + " partial class " + CSharp.Identifier(rootName.Substring(dot + 1)) + "\n"
				+ outer + "{\n" + fields + inner + (IsGroup ? "public" : "protected") + " virtual void Build()\n" + inner + "{\n" + body + inner + "}\n" + outer + "}\n";
			return "\n// This file has been generated by the GUI designer. Do not modify.\n"
				+ (dot < 0 ? type : "namespace " + rootName.Substring(0, dot) + "\n{\n" + type + "}\n");
		}

		#region Writing text

		private string NewId() => "w" + ++lastId;
		private void Statement(string text) => body.Append(indent).Append(text).Append(";\n");
		private void Comment(string text) => body.Append(indent).Append("// ").Append(text).Append('\n');
		private void Field(string type, string name) => fields.Append(indent, 0, indent.Length - 1).Append("private ").Append(CSharp.Global(type)).Append(' ').Append(CSharp.Identifier(name)).Append(";\n\n");
		private string Text(string value) => CSharp.String(value, indent + "\t\t");
		private string Localized(string value) => value.Length == 0 || !catalog.Settings.Gettext ? Text(value) : "global::" + catalog.Settings.GettextClass + ".GetString(" + Text(value) + ")";

		private string Localized(XmlElement property)
		{
			string value = property.InnerText;
			if(property.GetAttribute("context") == "yes" && value.IndexOf('|') != -1)
				value = value.Substring(value.IndexOf('|') + 1);
			return property.GetAttribute("translatable") == "yes" ? Localized(value) : Text(value);
		}

		#endregion

		#region Reading the markup

		private bool HasActions => SteticDocument.Children(root, "action-group").Any();
		private static IEnumerable<XmlElement> Properties(XmlElement element) => SteticDocument.Children(element, "property");
		private static XmlElement Property(XmlElement element, string name) => Properties(element).FirstOrDefault(p => p.GetAttribute("name") == name);
		private static string Value(XmlElement element, string name) => Property(element, name)?.InnerText;
		private static string Class(XmlElement widget) => widget.GetAttribute("class");

		/// <summary>Stetic does not let viewports be selected, so they have no name in the code.</summary>
		private bool IsUnselectable(XmlElement widget) =>
			widget != root && catalog.Is(Class(widget), "Gtk.Viewport");

		private string[][] ConstructorArguments(string type)
		{
			string gtk = catalog.GtkBase(type);
			if(gtk == null || !constructors.TryGetValue(gtk, out var arguments))
				return null;
			return type == gtk || !catalog.Find(type).HasDefaultConstructor ? arguments : null;
		}

		#endregion

		private string Create(XmlElement widget)
		{
			string type = Class(widget);
			string id = widget.GetAttribute("id");
			if(catalog.Find(type) == null)
				throw new GenerationException($"{rootName}: type {type} of element {id} was not found. Build the project or check the list of libraries.");
			string creation = Creation(widget, type, id);
			string variable;
			if(IsUnselectable(widget)) {
				variable = NewId();
				Statement(CSharp.Global(type) + " " + variable + " = " + creation);
			} else {
				Field(type, id);
				variable = "this." + CSharp.Identifier(id);
				Statement(variable + " = " + creation);
			}
			Build(widget, variable);
			return variable;
		}

		private string Creation(XmlElement widget, string type, string id)
		{
			var tree = SteticDocument.Children(widget, "node").FirstOrDefault();
			if(tree != null && HasActions) {
				foreach(var shared in SharedGroups(tree))
					Statement("this." + UiManager + ".InsertActionGroup(global::Stetic.ActionGroups.GetActionGroup(" + Text(shared) + "), " + includedGroups++ + ")");
				Statement("this." + UiManager + ".AddUiFromString(" + Text("<ui>" + UiNode(tree, id) + "</ui>") + ")");
				return "((" + CSharp.Global(type) + ")(this." + UiManager + ".GetWidget(\"/" + id + "\")))";
			}
			bool textCombo = Value(widget, "IsTextCombo") == "True";
			if(textCombo && (type == "Gtk.ComboBox" || type == "Gtk.ComboBoxEntry"))
				return CSharp.Global(type) + ".NewText()";
			if(catalog.GtkBase(type) is string gtk && createdWithNull.Contains(gtk) && (type == gtk || gtk == "Gtk.Expander" || !catalog.Find(type).HasDefaultConstructor))
				return "new " + CSharp.Global(type) + "(null)";
			var arguments = ConstructorArguments(type);
			if(arguments == null)
				return "new " + CSharp.Global(type) + "()";
			return "new " + CSharp.Global(type) + "(" + string.Join(", ", arguments.Select(a => {
				var property = Property(widget, a[0]);
				if(property != null)
					return Literal(property, a[1]);
				return a[0] == "Title" ? Localized(a[2]) : Literal(a[2], a[1]);
			})) + ")";
		}

		/// <summary>Groups of the project that the menu needs and that the view has not connected yet, in the order of use.</summary>
		private IEnumerable<string> SharedGroups(XmlElement tree)
		{
			var local = new HashSet<string>(SteticDocument.Children(root, "action-group").SelectMany(g => SteticDocument.Children(g, "action")).Select(a => a.GetAttribute("id")));
			var groups = SteticDocument.Children(root.OwnerDocument.DocumentElement, "action-group").ToList();
			foreach(var action in tree.SelectNodes("descendant-or-self::node/@action").OfType<XmlAttribute>().Select(a => a.Value).Where(a => a.Length > 0 && !local.Contains(a))) {
				string name = groups.FirstOrDefault(g => SteticDocument.Children(g, "action").Any(a => a.GetAttribute("id") == action))?.GetAttribute("name");
				if(name != null && sharedGroups.Add(name))
					yield return name;
			}
		}

		public static string UiNode(XmlElement node, string rootId)
		{
			string tag = node.GetAttribute("type").ToLowerInvariant();
			string action = node.GetAttribute("action");
			string name = node.GetAttribute("name");
			if(rootId != null)
				name = rootId;
			if(name.Length == 0)
				name = action;
			string head = "<" + tag + (name.Length > 0 ? " name='" + name + "'" : "") + (action.Length > 0 ? " action='" + action + "'" : "");
			string children = string.Concat(SteticDocument.Children(node, "node").Select(n => UiNode(n, null)));
			return children.Length == 0 ? head + "/>" : head + ">" + children + "</" + tag + ">";
		}

		private void Build(XmlElement widget, string variable)
		{
			string type = Class(widget);
			string id = widget.GetAttribute("id");
			bool top = widget == root;
			bool button = catalog.Is(type, "Gtk.Button") && !catalog.Is(type, "Gtk.CheckButton");
			expressions[id] = variable;

			string binContainer = null;
			if(type == "Gtk.Bin") {
				string attach = "global::Stetic.BinContainer.Attach(" + variable + ")";
				if(top && HasActions) {
					binContainer = NewId();
					attach = "Stetic.BinContainer " + binContainer + " = " + attach;
				}
				Statement(attach);
			}
			if(top && HasActions)
				ActionGroups();
			ContentBeforeProperties(widget, variable, type);

			string tooltip = Value(widget, "Tooltip");
			if(!string.IsNullOrEmpty(tooltip))
				Tooltip(variable, tooltip);
			Assign(widget, variable, type, id, top, button);

			XmlElement previousPage = null;
			foreach(var child in SteticDocument.Children(widget, "child").Where(c => !c.HasAttribute("internal-child"))) {
				if(child["widget"] != null)
					Child(widget, variable, type, child, ref previousPage);
				else
					previousPage = null;
			}
			foreach(var child in SteticDocument.Children(widget, "child").Where(c => c.HasAttribute("internal-child") && c["widget"] != null)) {
				string name = child.GetAttribute("internal-child");
				Comment("Internal child " + id + "." + name);
				string local = NewId();
				Statement(CSharp.Global(Class(child["widget"])) + " " + local + " = " + variable + "." + name);
				Build(child["widget"], local);
			}

			if(top && (type == "Gtk.Bin" || catalog.Is(type, "Gtk.Bin")))
				body.Append(indent).Append("if ((this.Child != null))\n").Append(indent).Append("{\n")
					.Append(indent).Append("\tthis.Child.ShowAll();\n").Append(indent).Append("}\n");
			if(binContainer != null)
				Statement(binContainer + ".SetUiManager(" + UiManager + ")");
			if(button)
				ButtonContent(widget, variable);
			if(top && catalog.Is(type, "Gtk.Window"))
				WindowSize(widget, variable);
			post.Add(() => AfterBuild(widget, variable, type, top));
		}

		/// <summary>TooltipMarkup appeared in GTK 2.12. Stetic treats projects without a stated version as older ones.</summary>
		private void Tooltip(string variable, string value)
		{
			var configuration = root.OwnerDocument.DocumentElement?["configuration"];
			if(Version.TryParse(configuration?["target-gtk-version"]?.InnerText ?? "", out var target) && target >= new Version(2, 12)) {
				Statement(variable + ".TooltipMarkup = " + Text(value));
				return;
			}
			if(tooltips == null) {
				tooltips = NewId();
				Statement("global::Gtk.Tooltips " + tooltips + " = new Gtk.Tooltips()");
			}
			Statement(tooltips + ".SetTip(" + variable + ", " + Text(value) + ", " + Text(value) + ")");
		}

		private void ContentBeforeProperties(XmlElement widget, string variable, string type)
		{
			var text = Property(widget, "Text");
			if(text != null && text.InnerText.Length > 0 && catalog.Is(type, "Gtk.TextView"))
				Statement(variable + ".Buffer.Text = " + Localized(text));
			var items = Property(widget, "Items");
			if(items != null && items.InnerText.Length > 0 && catalog.Is(type, "Gtk.ComboBox") && Value(widget, "IsTextCombo") == "True") {
				foreach(var item in items.InnerText.Split('\n'))
					Statement(variable + ".AppendText(" + Localized(item) + ")");
			}
		}

		private void Assign(XmlElement widget, string variable, string type, string id, bool top, bool button)
		{
			bool named = IsUnselectable(widget);
			void Name()
			{
				if(!named)
					Statement(variable + ".Name = " + Text(id));
				named = true;
			}

			var arguments = top ? null : ConstructorArguments(type);
			bool radio = catalog.Is(type, "Gtk.RadioButton");
			bool combo = catalog.Is(type, "Gtk.ComboBox");
			foreach(var property in Properties(widget)) {
				string name = property.GetAttribute("name");
				if(!beforeName.Contains(name))
					Name();
				if(notAssigned.Contains(name)
					|| arguments != null && arguments.Any(a => a[0] == name)
					|| button && buttonSpecial.Contains(name)
					|| name == "Type" && catalog.Is(type, "Gtk.Window")
					|| combo && (name == "Items" || name == "IsTextCombo")
					|| name == "Text" && catalog.Is(type, "Gtk.TextView"))
					continue;
				if(radio && name == "Group") {
					bool known = radioGroups.TryGetValue(property.InnerText, out var first);
					Statement(variable + ".Group = " + (known ? first + ".Group" : "new global::GLib.SList(global::System.IntPtr.Zero)"));
					if(!known)
						radioGroups[property.InnerText] = variable;
					continue;
				}
				// GTK activates the first radio button of a group itself. Stetic writes it or not depending on what was edited before; in real projects it is not written
				if(radio && name == "Active" && property.InnerText == "True" && !radioGroups.ContainsKey(Value(widget, "Group") ?? ""))
					continue;
				string target = name;
				if(name == "ButtonStyle" && catalog.Is(type, "Gtk.Toolbar"))
					target = "ToolbarStyle";
				var info = catalog.FindProperty(type, target);
				// The value of a scale and a scroll bar is set in the same way as their limits
				if((info == null && adjustment.Contains(name) || name == "Value" && (catalog.Is(type, "Gtk.Scale") || catalog.Is(type, "Gtk.Scrollbar"))) && catalog.FindProperty(type, "Adjustment") != null) {
					Statement(variable + ".Adjustment." + name + " = " + CSharp.Double(property.InnerText));
					continue;
				}
				if(name == "Alpha" && catalog.Is(type, "Gtk.ColorButton")) {
					// Without transparency there is nothing to write, and a constant needs no cast
					if(property.InnerText != "-1")
						Set(variable, name, property, "System.Int32");
					continue;
				}
				if(info != null && info.CanWrite)
					Set(variable, target, property, info.Type);
			}
			Name();
		}

		private bool Set(string variable, string name, XmlElement property, string type)
		{
			string value;
			try {
				value = Literal(property, type);
			} catch(Exception ex) when(ex is FormatException || ex is OverflowException) {
				warnings.Add($"{rootName}: value \"{property.InnerText}\" does not fit property {name} ({type}) and has been skipped");
				return false;
			}
			Statement(variable + "." + name + " = " + value);
			return true;
		}

		private void Child(XmlElement parent, string parentVariable, string parentType, XmlElement child, ref XmlElement previousPage)
		{
			var widget = child["widget"];
			if(Class(widget) == "Gtk.Viewport" && catalog.Is(parentType, "Gtk.ScrolledWindow") && !SteticDocument.Children(widget, "child").Any(c => c["widget"] != null))
				return;
			var packing = child["packing"];
			string role = packing == null ? null : Value(packing, "type");
			if(role == "tab") {
				Tab(parentVariable, widget, previousPage);
				previousPage = null;
				return;
			}
			if(role == "label_item") {
				string label = Create(widget);
				Statement(parentVariable + ".LabelWidget = " + label);
				return;
			}
			previousPage = widget;
			if(catalog.Is(parentType, "Gtk.CheckButton"))
				Statement(parentVariable + ".Remove(" + parentVariable + ".Child)");

			string packingType = catalog.FindPackingType(parentType) ?? "Gtk.Container+ContainerChild";
			Comment("Container child " + parent.GetAttribute("id") + "." + packingType);
			string variable = Create(widget);
			string response = Value(widget, "ResponseId") ?? "0";
			bool dialogButton = catalog.Is(parentType, "Gtk.ButtonBox") && parent.ParentNode is XmlElement holder && holder.GetAttribute("internal-child") == "ActionArea";
			if(dialogButton && response != "-1")
				Statement("this.AddActionWidget(" + variable + ", " + response + ")");
			else
				Statement(parentVariable + ".Add(" + variable + ")");
			Packing(parentVariable, variable, packingType, packing);
		}

		private void Packing(string parentVariable, string variable, string packingType, XmlElement packing)
		{
			// A number is always used up, even if there is nothing to write: that is what Stetic does
			string local = NewId();
			if(packing == null)
				return;
			int mark = body.Length;
			string type = CSharp.Global(packingType);
			Statement(type + " " + local + " = ((" + type + ")(" + parentVariable + "[" + variable + "]))");
			bool any = false;
			foreach(var property in Properties(packing)) {
				string name = property.GetAttribute("name");
				var info = catalog.FindProperty(packingType, name);
				if(name != "AutoSize" && info != null && info.CanWrite)
					any |= Set(local, name, property, info.Type);
			}
			if(!any)
				body.Length = mark;
		}

		private void Tab(string notebook, XmlElement widget, XmlElement page)
		{
			Comment("Notebook tab");
			string pageVariable;
			if(page == null) {
				pageVariable = NewId();
				Statement("global::Gtk.Label " + pageVariable + " = new global::Gtk.Label()");
				Statement(pageVariable + ".Visible = true");
				Statement(notebook + ".Add(" + pageVariable + ")");
			} else {
				pageVariable = expressions[page.GetAttribute("id")];
			}
			string label = Create(widget);
			Statement(notebook + ".SetTabLabel(" + pageVariable + ", " + label + ")");
			Statement(label + ".ShowAll()");
		}

		private void ButtonContent(XmlElement widget, string variable)
		{
			string kind = Value(widget, "Type");
			string stock = Value(widget, "StockId");
			var label = Property(widget, "Label");
			if(kind == "StockItem" && stock != null) {
				Statement(variable + ".UseUnderline = true");
				Statement(variable + ".Label = " + Text(stock));
			} else if(label != null && label.InnerText.Length > 0) {
				Statement(variable + ".Label = " + Localized(label));
			}
			string icon = Value(widget, "Icon");
			if(kind == "TextAndIcon") {
				string image = NewId();
				Statement("global::Gtk.Image " + image + " = new global::Gtk.Image()");
				if(!string.IsNullOrEmpty(icon))
					Statement(image + ".Pixbuf = " + Image(icon));
				Statement(variable + ".Image = " + image);
			}
		}

		private void WindowSize(XmlElement widget, string variable)
		{
			var size = widget.GetAttribute("design-size").Split(' ');
			if(size.Length != 2)
				size = new[] { "0", "0" };
			if(Property(widget, "DefaultWidth") == null)
				Statement(variable + ".DefaultWidth = " + size[0]);
			if(Property(widget, "DefaultHeight") == null)
				Statement(variable + ".DefaultHeight = " + size[1]);
		}

		private void AfterBuild(XmlElement widget, string variable, string type, bool top)
		{
			string mnemonic = Value(widget, "MnemonicWidget");
			if(mnemonic != null && expressions.TryGetValue(mnemonic, out var target))
				Statement(variable + ".MnemonicWidget = " + target);
			bool hidden = Value(widget, "Visible") == "False";
			if(hidden)
				Statement(variable + ".Hide()");
			if(Value(widget, "HasDefault") == "True")
				Statement(variable + ".HasDefault = true");
			if(top && !hidden && catalog.Is(type, "Gtk.Bin"))
				Statement(variable + ".Show()");
		}

		#region Actions, menus and events

		private void ActionGroups()
		{
			Statement("this." + UiManager + " = new global::Gtk.UIManager()");
			foreach(var group in SteticDocument.Children(root, "action-group")) {
				string variable = NewId();
				Statement("global::Gtk.ActionGroup " + variable + " = new global::Gtk.ActionGroup(" + Text(group.GetAttribute("name")) + ")");
				foreach(var action in SteticDocument.Children(group, "action"))
					CreateAction(action, variable);
				Statement("this." + UiManager + ".InsertActionGroup(" + variable + ", " + includedGroups++ + ")");
			}
			if(catalog.Is(Class(root), "Gtk.Window"))
				Statement("this.AddAccelGroup(this." + UiManager + ".AccelGroup)");
		}

		private static string ActionType(XmlElement action)
		{
			switch(Value(action, "Type")) {
				case "Radio": return "Gtk.RadioAction";
				case "Toggle": return "Gtk.ToggleAction";
				default: return "Gtk.Action";
			}
		}

		private void CreateAction(XmlElement action, string group)
		{
			string id = action.GetAttribute("id");
			string type = ActionType(action);
			string variable = "this." + CSharp.Identifier(id);
			string Argument(string name, bool localize)
			{
				string value = Value(action, name);
				return value == null || value.Length == 0 && name != "Tooltip" ? "null" : localize ? Localized(value) : Text(value);
			}

			Field(type, id);
			expressions[id] = variable;
			Statement(variable + " = new " + CSharp.Global(type) + "(" + Text(id) + ", " + Argument("Label", true) + ", " + Argument("Tooltip", true) + ", "
				+ Argument("StockId", false) + (type == "Gtk.RadioAction" ? ", " + (Value(action, "Value") ?? "0") : "") + ")");
			if(type == "Gtk.RadioAction") {
				string key = Value(action, "Group") ?? "";
				bool known = radioGroups.TryGetValue("action:" + key, out var first);
				Statement(variable + ".Group = " + (known ? first + ".Group" : "new global::GLib.SList(global::System.IntPtr.Zero)"));
				if(!known)
					radioGroups["action:" + key] = variable;
			} else if(type == "Gtk.ToggleAction") {
				if(Value(action, "Active") == "True")
					Statement(variable + ".Active = true");
				if(Value(action, "DrawAsRadio") == "True")
					Statement(variable + ".DrawAsRadio = true");
			}
			var handled = new[] { "Name", "Type", "Label", "Tooltip", "StockId", "Value", "Group", "Active", "DrawAsRadio", "Accelerator" };
			foreach(var property in Properties(action).Where(p => !handled.Contains(p.GetAttribute("name")))) {
				var info = catalog.FindProperty(type, property.GetAttribute("name"));
				if(info != null && info.CanWrite)
					Set(variable, info.Name, property, info.Type);
			}
			Statement(group + ".Add(" + variable + ", " + Argument("Accelerator", false) + ")");
		}

		private void Signals(XmlElement widget)
		{
			string type = Class(widget);
			Attach(widget, type);
			if(widget == root) {
				foreach(var action in SteticDocument.Children(root, "action-group").SelectMany(g => SteticDocument.Children(g, "action")))
					Attach(action, ActionType(action));
			}
			var children = SteticDocument.Children(widget, "child").Where(c => c["widget"] != null).ToList();
			// GTK defines the traversal order: a table returns its children from the end, a Box first those packed at the start, then from the end those packed at the end
			if(catalog.Is(type, "Gtk.Table"))
				children.Reverse();
			else if(catalog.Is(type, "Gtk.Box")) {
				var atEnd = children.Where(c => c["packing"] != null && Value(c["packing"], "PackType") == "End").Reverse().ToList();
				children = children.Except(atEnd).Concat(atEnd).ToList();
			}
			foreach(var child in children)
				Signals(child["widget"]);
		}

		private void Attach(XmlElement element, string type)
		{
			foreach(var signal in SteticDocument.Children(element, "signal")) {
				string name = signal.GetAttribute("name");
				string handler = catalog.FindEvent(type, name);
				// Stetic would silently lose the subscription. It is better to stop than to break the view
				if(handler == null)
					throw new GenerationException($"{rootName}: {type} has no event {name} (element {element.GetAttribute("id")})");
				Statement(expressions[element.GetAttribute("id")] + "." + name + " += new global::" + handler + "(this." + CSharp.Identifier(signal.GetAttribute("handler")) + ")");
			}
		}

		#endregion

		#region Values

		private string Literal(XmlElement property, string type)
		{
			if(type == "System.String")
				return Localized(property);
			if(type == "System.String[]") {
				bool localize = property.GetAttribute("translatable") == "yes";
				return "new string[] {\n" + string.Join(",\n", property.InnerText.Split('\n').Select(s => indent + "\t\t" + (localize ? Localized(s) : Text(s)))) + "}";
			}
			return Literal(property.InnerText, type);
		}

		private string Literal(string value, string type)
		{
			var culture = CultureInfo.InvariantCulture;
			switch(type) {
				case "System.String": return Text(value);
				case "System.Boolean": return bool.Parse(value) ? "true" : "false";
				case "System.Byte": return byte.Parse(value, culture).ToString(culture);
				case "System.Int16": return short.Parse(value, culture).ToString(culture);
				case "System.Int32": return int.Parse(value, culture).ToString(culture);
				case "System.Int64": return long.Parse(value, culture).ToString(culture);
				case "System.UInt16": return "((ushort)(" + ushort.Parse(value, culture).ToString(culture) + "))";
				case "System.UInt32": return "((uint)(" + uint.Parse(value, culture).ToString(culture) + "))";
				case "System.UInt64": return "ulong.Parse(\"" + ulong.Parse(value, culture).ToString(culture) + "\")";
				case "System.Single": return CSharp.Float(value);
				case "System.Double": return CSharp.Double(value);
				case "System.Decimal": return decimal.Parse(value, culture).ToString(culture) + "m";
				case "System.Char":
					if(value.Length != 1)
						throw new FormatException();
					return CSharp.Char(value);
				case "System.DateTime": return "new global::System.DateTime(" + long.Parse(value, culture).ToString(culture) + ")";
				case "System.TimeSpan": return "new global::System.TimeSpan(" + long.Parse(value, culture).ToString(culture) + ")";
				case "Gdk.Pixbuf": return Image(value);
			}
			var info = catalog.Find(type);
			if(info == null || !info.IsEnum)
				throw new GenerationException($"{rootName}: value type {type} is not supported");
			long number = 0;
			foreach(var part in value.Split('|', ',').Select(p => p.Trim()).Where(p => p.Length > 0)) {
				if(!info.EnumValues.TryGetValue(part, out var flag) && !long.TryParse(part, NumberStyles.AllowLeadingSign, culture, out flag))
					throw new FormatException();
				number |= flag;
			}
			return "((" + CSharp.Global(type) + ")(" + number.ToString(culture) + "))";
		}

		private string Image(string value) => ImageCode(value, "this", Text, catalog.Settings);

		internal static string ImageCode(string value, string owner, Func<string, string> text, DesignSettings settings)
		{
			int colon = value.IndexOf(':');
			string source = colon < 0 ? "" : value.Substring(0, colon);
			string name = value.Substring(colon + 1);
			switch(source) {
				case "resource":
					return "global::" + settings.ImageLoaderClass + ".LoadFromResource(" + text(name) + ")";
				case "file":
					return "new global::Gdk.Pixbuf(global::System.IO.Path.Combine(global::System.AppDomain.CurrentDomain.BaseDirectory, " + text(name) + "))";
				case "stock":
				case "theme":
					int space = name.LastIndexOf(' ');
					if(space > 0)
						return "global::Stetic.IconLoader.LoadIcon(" + owner + ", " + text(name.Substring(0, space)) + ", global::Gtk.IconSize." + name.Substring(space + 1) + ")";
					break;
			}
			throw new GenerationException("Unknown image source: " + value);
		}

		#endregion
	}
}

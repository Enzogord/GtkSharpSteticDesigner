using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	public enum PropertyKind { Text, Flag, Choice, Image, Flags, Accelerator }

	public enum PropertyGroup { Element, Property, Packing, Event }

	public sealed class PropertyEntry
	{
		public PropertyGroup Group;
		public string Name;
		public PropertyKind Kind;
		public string Value = "";
		/// <summary>Written in the markup. Otherwise Value shows the control's own value if it is known.</summary>
		public bool IsSet;
		/// <summary>The property is set or is usually set on such controls.</summary>
		public bool IsUsual;
		public bool IsReadOnly;
		/// <summary>The value must be a number.</summary>
		public bool IsNumber;
		/// <summary>The options are all the values there are. Otherwise they are only suggestions.</summary>
		public bool IsExact;
		/// <summary>Whether the written text is translated, null if it is not a text that can be.</summary>
		public bool? IsTranslated;
		/// <summary>The control's own value, null if unknown.</summary>
		public string Default;
		public IReadOnlyList<string> Options = new string[0];
	}

	/// <summary>What can be changed on an element: properties, packing and events.</summary>
	public static class PropertyList
	{
		private static readonly HashSet<string> numbers = new HashSet<string> {
			"System.Byte", "System.Int16", "System.Int32", "System.Int64", "System.UInt16", "System.UInt32", "System.UInt64", "System.Single", "System.Double", "System.Decimal"
		};
		private static readonly HashSet<string> technical = new HashSet<string> {
			"MemberName", "Name", "Flags", "State", "HasFocus", "IsFocus", "HasGrab", "ChildVisible", "RedrawOnAllocate", "AppPaintable", "DoubleBuffered",
			"AutoSize", "XExpand", "XFill", "XShrink", "YExpand", "YFill", "YShrink", "UseStock", "label", "type", "Size", "ShowScrollbars", "Direction", "CompositeName", "ResizeMode", "ReallocateRedraws"
		};

		public static IReadOnlyList<PropertyEntry> Describe(XmlElement widget, bool isRoot, TypeCatalog catalog, Conventions conventions, IReadOnlyDictionary<string, string> defaults = null)
		{
			var result = new List<PropertyEntry>();
			string type = widget.Class();
			var used = conventions.UsedProperties(type);
			result.Add(new PropertyEntry { Group = PropertyGroup.Element, Name = "Name", Value = widget.Id(), IsSet = true, IsUsual = true, IsReadOnly = isRoot });
			result.Add(new PropertyEntry { Group = PropertyGroup.Element, Name = "Class", Value = type, IsSet = true, IsUsual = true, IsReadOnly = true });
			if(isRoot) {
				var size = widget.GetAttribute("design-size").Split(' ');
				result.Add(new PropertyEntry { Group = PropertyGroup.Element, Name = "DesignWidth", Value = size[0], IsSet = true, IsUsual = true });
				result.Add(new PropertyEntry { Group = PropertyGroup.Element, Name = "DesignHeight", Value = size.Length > 1 ? size[1] : "", IsSet = true, IsUsual = true });
			}

			var entries = new Dictionary<string, PropertyEntry>();
			PropertyEntry Add(string name, PropertyKind kind, params string[] options) =>
				entries[name] = new PropertyEntry { Group = PropertyGroup.Property, Name = name, Kind = kind, Options = options };

			foreach(var property in catalog.Chain(type).SelectMany(t => t.Properties.Values).Where(p => !technical.Contains(p.Name)).GroupBy(p => p.Name).Select(g => g.First()).Where(p => p.CanWrite))
				if(Entry(property, catalog) is PropertyEntry entry)
					entries[property.Name] = entry;
			Add("Visible", PropertyKind.Flag);
			Add("Tooltip", PropertyKind.Text);
			Add("HasDefault", PropertyKind.Flag);
			if(isRoot)
				Add("GeneratePublic", PropertyKind.Flag);
			var root = widget;
			while(root.ParentNode is XmlElement parent && parent.LocalName != "stetic-interface")
				root = parent;
			if(catalog.Is(type, "Gtk.Label"))
				Add("MnemonicWidget", PropertyKind.Choice, Markup.Widgets(root).Skip(1).Select(w => w.Id()).Where(i => i != widget.Id()).ToArray());
			if(catalog.Is(type, "Gtk.RadioButton"))
				Add("Group", PropertyKind.Choice, Markup.Widgets(root).Select(w => w.Value("Group")).Where(g => g != null).Distinct().ToArray());
			else if(catalog.Is(type, "Gtk.Button") && !catalog.Is(type, "Gtk.CheckButton")) {
				Add("Type", PropertyKind.Choice, "TextOnly", "TextAndIcon", "StockItem", "Custom");
				Add("Icon", PropertyKind.Image);
				Add("StockId", PropertyKind.Text);
				if((widget.ParentNode?.ParentNode as XmlElement)?.ParentNode is XmlElement holder && holder.GetAttribute("internal-child") == "ActionArea")
					Add("ResponseId", PropertyKind.Text);
			}
			if(catalog.Is(type, "Gtk.CheckButton"))
				Add("HasLabel", PropertyKind.Flag);
			if(isRoot && catalog.Is(type, "Gtk.Dialog")) {
				Add("Buttons", PropertyKind.Text);
				Add("HelpButton", PropertyKind.Flag);
			}
			if(catalog.Is(type, "Gtk.ComboBox")) {
				Add("IsTextCombo", PropertyKind.Flag);
				if(widget.Value("IsTextCombo") == "True")
					Add("Items", PropertyKind.Text);
			}
			if(catalog.FindProperty(type, "Adjustment") != null && (catalog.Is(type, "Gtk.Range") || catalog.Is(type, "Gtk.SpinButton")))
				foreach(var name in new[] { "Lower", "Upper", "StepIncrement", "PageIncrement", "PageSize" })
					Add(name, PropertyKind.Text);
			if(catalog.Is(type, "Gtk.Toolbar"))
				Add("ButtonStyle", PropertyKind.Choice, "Icons", "Text", "Both", "BothHoriz");

			if(catalog.Is(type, "Gtk.Toolbar")) {
				// Stetic keeps it in the markup under the name of the property of GTK
				entries.Remove("IconSize");
				var size = Add("ButtonIconSize", PropertyKind.Choice, "Default", "Menu", "SmallToolbar", "LargeToolbar", "Button", "Dnd", "Dialog");
				size.IsExact = true;
				if(widget.Value("IconSize") is string written) {
					size.Value = written;
					size.IsSet = true;
				}
			}

			// What is written in the markup is always shown, even if the control no longer has such a property
			foreach(var property in widget.Elements("property").Where(p => !technical.Contains(p.GetAttribute("name")) && !(p.GetAttribute("name") == "IconSize" && catalog.Is(type, "Gtk.Toolbar")))) {
				if(!entries.TryGetValue(property.GetAttribute("name"), out var entry))
					entry = Add(property.GetAttribute("name"), PropertyKind.Text);
				entry.Value = property.InnerText;
				entry.IsSet = true;
				if(entry.Kind == PropertyKind.Text && !entry.IsNumber)
					entry.IsTranslated = property.GetAttribute("translatable") == "yes" ? true : CanBeTranslated(type, entry.Name, catalog, conventions) ? false : (bool?)null;
			}
			foreach(var entry in entries.Values) {
				entry.IsNumber |= entry.Name == "Buttons";
				entry.IsUsual = entry.IsSet || entry.Name == "Buttons" || entry.Name == "HelpButton" || entry.Kind == PropertyKind.Image || entry.Name == "Type" || entry.Name == "ButtonStyle" || used.Contains(entry.Name) || entry.Name == "WidthRequest" || entry.Name == "HeightRequest" || entry.Name == "Visible" || entry.Name == "Tooltip" || entry.Name == "Sensitive";
				entry.Default = entry.Name == "Visible" || entry.Name == "GeneratePublic" ? "True" : entry.Name == "HasDefault" ? "False" : entry.Name == "Tooltip" ? "" : null;
				if(entry.Default == null && defaults != null && defaults.TryGetValue(entry.Name, out var value))
					entry.Default = value;
				if(!entry.IsSet)
					entry.Value = entry.Default ?? "";
			}
			result.AddRange(entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal));

			if(widget.ParentNode is XmlElement child && child.LocalName == "child" && !child.HasAttribute("internal-child") && child["packing"]?.Value("type") == null)
				result.AddRange(Packing(child, catalog));

			var handled = widget.Elements("signal").ToList();
			var usedEvents = conventions.UsedEvents(type);
			result.AddRange(catalog.Chain(type).SelectMany(t => t.Events.Keys).Concat(handled.Select(s => s.GetAttribute("name"))).Distinct().OrderBy(e => e, StringComparer.Ordinal).Select(name => {
				string handler = handled.FirstOrDefault(s => s.GetAttribute("name") == name)?.GetAttribute("handler");
				return new PropertyEntry { Group = PropertyGroup.Event, Name = name, Value = handler ?? "", IsSet = handler != null, IsUsual = handler != null || usedEvents.Contains(name),
					Kind = PropertyKind.Choice, Options = new[] { HandlerName(widget.Id(), name) } };
			}));
			return result;
		}

		private static bool CanBeTranslated(string type, string name, TypeCatalog catalog, Conventions conventions) =>
			ControlDescription.For(type, catalog)?.FindProperty(name)?.IsTranslatable ?? catalog.LibraryProperties(type).FirstOrDefault(p => p.Name == name)?.IsTranslatable ?? conventions.IsTranslatable(name);

		/// <summary>The same for a button or a separator of a toolbar.</summary>
		public static IReadOnlyList<PropertyEntry> Describe(BarItem item)
		{
			var result = new List<PropertyEntry>();
			bool isReadOnly = item.Action == null || item.SharedGroup != null;
			PropertyEntry Add(PropertyGroup group, string name, string value, bool isUsual, PropertyKind kind = PropertyKind.Text, params string[] options)
			{
				var entry = new PropertyEntry { Group = group, Name = name, Value = value ?? "", IsSet = value != null, IsUsual = isUsual || value != null, Kind = kind, Options = options, IsReadOnly = isReadOnly };
				result.Add(entry);
				return entry;
			}
			if(!item.IsSeparator)
				Add(PropertyGroup.Element, "Name", item.ActionName, true);
			Add(PropertyGroup.Element, "Class", item.IsSeparator ? "Separator" : item.Action == null ? "The action does not exist" : item.Type, true).IsReadOnly = true;
			if(item.SharedGroup != null)
				Add(PropertyGroup.Element, "Shared group", item.SharedGroup, true);
			else if(item.Action?.ParentNode is XmlElement group)
				// A new name typed here makes a new group of the view
				Add(PropertyGroup.Element, "ActionGroup", group.GetAttribute("name"), true, PropertyKind.Choice,
					((XmlElement)group.ParentNode).Elements("action-group").Select(g => g.GetAttribute("name")).ToArray()).IsReadOnly = false;
			if(item.Action == null)
				return result;

			bool isToggle = item.Type == "Gtk.ToggleAction", isRadio = item.Type == "Gtk.RadioAction";
			void Property(string name, PropertyKind kind, bool isUsual = false, params string[] options)
			{
				var entry = Add(PropertyGroup.Property, name, item.Action.Value(name), isUsual, kind, options);
				entry.Default = ControlDescription.Find("Gtk.Action").FindProperty(name)?.Default;
				if(!entry.IsSet)
					entry.Value = entry.Default ?? "";
				else if(kind == PropertyKind.Text) {
					var written = item.Action.Elements("property").First(p => p.GetAttribute("name") == name);
					entry.IsTranslated = written.GetAttribute("translatable") == "yes" ? true : ControlDescription.Find("Gtk.Action").FindProperty(name)?.IsTranslatable == true ? false : (bool?)null;
				}
			}
			Property("Accelerator", PropertyKind.Accelerator);
			if(isToggle || isRadio)
				Property("Active", PropertyKind.Flag, true);
			if(isToggle)
				Property("DrawAsRadio", PropertyKind.Flag);
			if(isRadio)
				Property("Group", PropertyKind.Choice, true, ((XmlElement)item.Action.ParentNode).Elements("action").Select(a => a.Value("Group")).Where(g => !string.IsNullOrEmpty(g)).Distinct().ToArray());
			Property("HideIfEmpty", PropertyKind.Flag);
			Property("IsImportant", PropertyKind.Flag);
			Property("Label", PropertyKind.Text, true);
			Property("Sensitive", PropertyKind.Flag, true);
			Property("ShortLabel", PropertyKind.Text, true);
			Property("StockId", PropertyKind.Image, true);
			Property("Tooltip", PropertyKind.Text, true);
			Property("Type", PropertyKind.Choice, true, "Action", "Toggle", "Radio");
			if(isRadio)
				Property("Value", PropertyKind.Text, true);
			foreach(var name in new[] { "Visible", "VisibleHorizontal", "VisibleOverflown", "VisibleVertical" })
				Property(name, PropertyKind.Flag, name == "Visible");

			var handled = item.Action.Elements("signal").ToList();
			var events = new List<string> { "Activated" };
			if(isRadio)
				events.Add("Changed");
			if(isToggle || isRadio)
				events.Add("Toggled");
			foreach(var name in events.Concat(handled.Select(s => s.GetAttribute("name"))).Distinct())
				Add(PropertyGroup.Event, name, handled.FirstOrDefault(s => s.GetAttribute("name") == name)?.GetAttribute("handler"), true, PropertyKind.Choice, HandlerName(item.ActionName, name));
			return result;
		}

		private static string HandlerName(string id, string signal) => "On" + char.ToUpperInvariant(LastPart(id)[0]) + LastPart(id).Substring(1) + signal;

		private static string LastPart(string id) => id.Substring(id.LastIndexOf('.') + 1);

		private static IEnumerable<PropertyEntry> Packing(XmlElement child, TypeCatalog catalog)
		{
			string container = ((XmlElement)child.ParentNode).Class();
			string type = catalog.FindPackingType(container);
			if(type == null)
				yield break;
			var values = child["packing"];
			var usual = new Dictionary<string, string> {
				["Expand"] = "True", ["Fill"] = "True", ["Padding"] = "0", ["PackType"] = "Start", ["TopAttach"] = "0", ["BottomAttach"] = "1", ["LeftAttach"] = "0", ["RightAttach"] = "1",
				["XOptions"] = "Expand, Fill", ["YOptions"] = "Expand, Fill", ["XPadding"] = "0", ["YPadding"] = "0", ["Resize"] = "True", ["Shrink"] = "True"
			};
			foreach(var property in catalog.Chain(type).SelectMany(t => t.Properties.Values).Where(p => p.CanWrite && !technical.Contains(p.Name)).GroupBy(p => p.Name).Select(g => g.First()).OrderBy(p => p.Name, StringComparer.Ordinal)) {
				var entry = Entry(property, catalog);
				if(entry == null)
					continue;
				entry.Group = PropertyGroup.Packing;
				entry.IsUsual = true;
				string value = values?.Value(property.Name);
				entry.IsSet = value != null;
				entry.Default = property.Name != "Position" && usual.TryGetValue(property.Name, out var other) ? other : null;
				entry.Value = value ?? entry.Default ?? "0";
				yield return entry;
			}
		}

		private static PropertyEntry Entry(CatalogProperty property, TypeCatalog catalog)
		{
			var entry = new PropertyEntry { Group = PropertyGroup.Property, Name = property.Name };
			if(property.Type == "System.Boolean") {
				entry.Kind = PropertyKind.Flag;
			} else if(catalog.Find(property.Type)?.IsEnum == true) {
				entry.Kind = catalog.Find(property.Type).IsFlags ? PropertyKind.Flags : PropertyKind.Choice;
				entry.IsExact = true;
				entry.Options = catalog.Find(property.Type).EnumValues.OrderBy(v => v.Value).Select(v => v.Key).ToList();
			} else if(property.Type == "Gdk.Pixbuf") {
				entry.Kind = PropertyKind.Image;
			} else if(!numbers.Contains(property.Type) && property.Type != "System.String" && property.Type != "System.Char" && property.Type != "System.String[]") {
				return null;
			}
			entry.IsNumber = numbers.Contains(property.Type);
			return entry;
		}

		/// <summary>Why the value does not fit, null if it does. The property editor offers only the right values, others can pass anything.</summary>
		public static string FindProblem(PropertyEntry entry, string value)
		{
			if(entry.IsReadOnly)
				return entry.Name + " cannot be changed";
			if(entry.Kind == PropertyKind.Flag && value != "True" && value != "False")
				return entry.Name + " must be True or False";
			if(entry.IsNumber && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
				return entry.Name + " must be a number";
			// Flags are combined with a comma
			if(entry.IsExact && !(entry.Kind == PropertyKind.Flags && value == "0") && value.Split(',').Any(v => !entry.Options.Contains(v.Trim())))
				return entry.Name + " must be one of: " + string.Join(", ", entry.Options);
			return null;
		}
	}
}

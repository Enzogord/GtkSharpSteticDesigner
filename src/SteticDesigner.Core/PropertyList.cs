using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace SteticDesigner.Core
{
	public enum PropertyKind { Text, Flag, Choice, Image }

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
			"AutoSize", "XExpand", "XFill", "XShrink", "YExpand", "YFill", "YShrink", "UseStock", "label", "type", "Size", "ShowScrollbars", "IsTextCombo", "Direction", "CompositeName", "ResizeMode", "ReallocateRedraws"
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
			if(catalog.Is(type, "Gtk.ComboBox") && widget.Value("IsTextCombo") == "True")
				Add("Items", PropertyKind.Text);
			if(catalog.FindProperty(type, "Adjustment") != null && (catalog.Is(type, "Gtk.Range") || catalog.Is(type, "Gtk.SpinButton")))
				foreach(var name in new[] { "Lower", "Upper", "StepIncrement", "PageIncrement", "PageSize" })
					Add(name, PropertyKind.Text);
			if(catalog.Is(type, "Gtk.Toolbar"))
				Add("ButtonStyle", PropertyKind.Choice, "Icons", "Text", "Both", "BothHoriz");

			// What is written in the markup is always shown, even if the control no longer has such a property
			foreach(var property in widget.Elements("property").Where(p => !technical.Contains(p.GetAttribute("name")))) {
				if(!entries.TryGetValue(property.GetAttribute("name"), out var entry))
					entry = Add(property.GetAttribute("name"), PropertyKind.Text);
				entry.Value = property.InnerText;
				entry.IsSet = true;
			}
			foreach(var entry in entries.Values) {
				entry.IsUsual = entry.IsSet || entry.Kind == PropertyKind.Image || entry.Name == "Type" || used.Contains(entry.Name) || entry.Name == "WidthRequest" || entry.Name == "HeightRequest" || entry.Name == "Visible" || entry.Name == "Tooltip" || entry.Name == "Sensitive";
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
					Kind = PropertyKind.Choice, Options = new[] { "On" + char.ToUpperInvariant(LastPart(widget.Id())[0]) + LastPart(widget.Id()).Substring(1) + name } };
			}));
			return result;
		}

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
				entry.Kind = PropertyKind.Choice;
				entry.Options = catalog.Find(property.Type).EnumValues.OrderBy(v => v.Value).Select(v => v.Key).ToList();
			} else if(property.Type == "Gdk.Pixbuf") {
				entry.Kind = PropertyKind.Image;
			} else if(!numbers.Contains(property.Type) && property.Type != "System.String" && property.Type != "System.Char" && property.Type != "System.String[]") {
				return null;
			}
			return entry;
		}
	}
}

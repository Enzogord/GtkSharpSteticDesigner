using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// The packing that Stetic chooses itself for elements with AutoSize. An element takes the free space if it can stretch, and a container can stretch
	/// if its contents can, so that one edit may change the packing of the containers around it.
	/// </summary>
	public sealed class PackingRules
	{
		private readonly TypeCatalog catalog;
		private readonly Conventions conventions;

		public PackingRules(TypeCatalog catalog, Conventions conventions)
		{
			this.catalog = catalog;
			this.conventions = conventions;
		}

		/// <summary>Whether each packed element of the view stretches along H and V. Null where Stetic does not decide.</summary>
		public Dictionary<XmlElement, bool?[]> Choices(XmlElement root)
		{
			var result = new Dictionary<XmlElement, bool?[]>();
			foreach(var container in Markup.Widgets(root))
				foreach(var child in EmptySlot.Children(container).Where(c => IsAutomatic(c) && c["widget"] != null))
					if(IsBox(container))
						result[child] = new bool?[] { Stretches(child, IsHorizontal(container), true) };
					else if(IsTable(container))
						result[child] = new[] { InTable(container, child, true), InTable(container, child, false) };
			return result;
		}

		/// <summary>Writes the choices that an edit has changed. The rest stays as it is, even if it differs from the rules.</summary>
		public void Apply(XmlElement root, Dictionary<XmlElement, bool?[]> before, Action<XmlElement, string, string> write)
		{
			foreach(var choice in Choices(root)) {
				var packing = choice.Key["packing"];
				before.TryGetValue(choice.Key, out var old);
				if(choice.Value.Length == 1) {
					if(old == null || old.Length != 1 || old[0] != choice.Value[0])
						foreach(var name in new[] { "Expand", "Fill" })
							write(packing, name, choice.Value[0] == true ? "True" : "False");
					continue;
				}
				for(int i = 0; i < 2; i++) {
					if(choice.Value[i] == null || old != null && old.Length == 2 && old[i] == choice.Value[i])
						continue;
					string axis = i == 0 ? "X" : "Y";
					write(packing, axis + "Options", choice.Value[i] == true ? "Expand, Fill" : "Fill");
				}
			}
		}

		private static bool IsAutomatic(XmlElement child) => child["packing"]?.Value("AutoSize") == "True";

		private bool IsBox(XmlElement widget) => catalog.Is(widget.Class(), "Gtk.Box") && !catalog.Is(widget.Class(), "Gtk.ButtonBox");
		private bool IsHorizontal(XmlElement widget) => catalog.Is(widget.Class(), "Gtk.HBox");
		private bool IsTable(XmlElement widget) => catalog.Is(widget.Class(), "Gtk.Table");

		/// <summary>An empty place always stretches. A new menu bar is selected while a box decides about it, and a selected one does not stretch.</summary>
		private bool Stretches(XmlElement child, bool horizontal, bool inBox = false)
		{
			var widget = child["widget"];
			if(widget == null)
				return true;
			string axis = horizontal ? "H" : "V", type = widget.Class();
			var description = ControlDescription.For(type, catalog);
			string own = description?.Name ?? "";
			var library = own == type ? null : catalog.Find(type)?.Library;
			if(!EmptySlot.IsContainer(widget) || own == "Gtk.Statusbar") {
				if(own != type && widget.Value("HasLabel") == "False")
					return true;
				if(own != type && own != "Gtk.Bin" && library != null && description.InLibrary(library) is ControlDescription.LibraryVariant variant)
					return (inBox ? variant.Stretch : variant.StretchInTable).Contains(axis);
				if(own == "Gtk.Toolbar" || own == "Gtk.ScrolledWindow")
					return own == "Gtk.ScrolledWindow" || (widget.Value("Orientation") != "Vertical") == horizontal;
				return own == type ? (inBox ? description.Stretch : description.StretchInTable).Contains(axis) : conventions.UsuallyStretches(type, horizontal);
			}
			switch(own) {
				case "Gtk.Notebook":
					return EmptySlot.Children(widget).Any(c => Stretches(c, horizontal));
				case "Gtk.Table":
					return TableStretches(widget, horizontal);
				case "Gtk.ScrolledWindow":
					// Stetic knows that a container always stretches only for the classes of GTK themselves
					if(library == null)
						return true;
					break;
				case "Gtk.HPaned":
				case "Gtk.HButtonBox":
					if(horizontal && library == null)
						return true;
					break;
				case "Gtk.VPaned":
				case "Gtk.VButtonBox":
					if(!horizontal && library == null)
						return true;
					break;
			}
			// Along the container one stretching element is enough, across it all of them have to stretch. Only HBox counts as a horizontal one
			var children = widget.Elements("child").Where(c => !c.HasAttribute("internal-child")).ToList();
			// The button whose text has just been taken away has no place yet
			if(children.Count == 0 && EmptySlot.IsOpenButton(widget))
				return widget.Value("Type") != "Custom";
			return IsHorizontal(widget) == horizontal ? children.Any(c => Stretches(c, horizontal)) : children.All(c => Stretches(c, horizontal));
		}

		#region Table

		private static int Number(XmlElement owner, string name, int other) => int.TryParse(owner?.Value(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : other;

		private static int First(XmlElement child, bool horizontal) => Number(child["packing"], horizontal ? "LeftAttach" : "TopAttach", 0);
		private static int Last(XmlElement child, bool horizontal) => Number(child["packing"], horizontal ? "RightAttach" : "BottomAttach", 1);

		private bool TableStretches(XmlElement table, bool horizontal) =>
			Enumerable.Range(0, Number(table, horizontal ? "NColumns" : "NRows", 1)).Any(line => LineStretches(table, line, horizontal));

		/// <summary>A row or a column stretches if everything in it can.</summary>
		private bool LineStretches(XmlElement table, int line, bool horizontal) =>
			EmptySlot.Children(table).Where(c => c["widget"] != null && First(c, horizontal) <= line && line < Last(c, horizontal)).All(c => IsAutomatic(c) && Stretches(c, horizontal));

		/// <summary>Null for an element that takes several rows or columns: Stetic leaves its options alone.</summary>
		private bool? InTable(XmlElement table, XmlElement child, bool horizontal) =>
			Last(child, horizontal) == First(child, horizontal) + 1 ? LineStretches(table, First(child, horizontal), horizontal) : (bool?)null;

		#endregion
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>What the context menu of the original does in one step.</summary>
	public sealed partial class ViewEditor
	{
		/// <summary>
		/// The state of an option of the packing: "Expand" and "Fill" in a box, "XExpand", "XFill", "YExpand" and "YFill" in a table.
		/// Null if the element is not in such a container.
		/// </summary>
		public bool? Option(string id, string name)
		{
			if(BarItem.IsItem(id) || !(Markup.Widgets(Root).FirstOrDefault(w => w.Id() == id)?.ParentNode is XmlElement child) || !(child.ParentNode is XmlElement container)
				|| child.HasAttribute("internal-child") || child["packing"]?.Value("type") != null)
				return null;
			var packing = child["packing"];
			bool isCell = name.StartsWith("X") || name.StartsWith("Y");
			if(isCell)
				return Is(container, "Gtk.Table") ? (packing?.Value(name.Substring(0, 1) + "Options") ?? "Expand, Fill").Split(',', '|').Any(o => o.Trim() == name.Substring(1)) : (bool?)null;
			return Is(container, "Gtk.Box") && !Is(container, "Gtk.ButtonBox") ? (packing?.Value(name) ?? "True") == "True" : (bool?)null;
		}

		/// <summary>Turns an option of the packing on or off. The designer stops choosing the packing of the element itself.</summary>
		public void ToggleOption(string id, string name)
		{
			bool value = Option(id, name) ?? throw new EditException("The element has no option " + name);
			Change(() => {
				var child = ChildOf(Find(id));
				if(child["packing"] == null)
					Markup.InsertAfter(child, Markup.New(child, "packing"), child["widget"]);
				Write(child["packing"], "AutoSize", "False");
				WritePacking(child["packing"], name, value ? "False" : "True");
			});
		}

		/// <summary>Makes the space around the contents of a container wider or narrower.</summary>
		public void ChangeBorderWidth(string id, int delta)
		{
			var widget = Find(id);
			if(IsAction(widget) || !catalog.Is(widget.Class(), "Gtk.Container"))
				throw new EditException("Only containers have a border");
			int width = Math.Max(0, Number(widget, "BorderWidth", 0) + delta);
			SetProperty(id, "BorderWidth", width.ToString(CultureInfo.InvariantCulture), width == 0);
		}

		/// <summary>Puts the text of a label to the "Left", to the "Center" or to the "Right".</summary>
		public void AlignText(string id, string side)
		{
			if(!catalog.Is(Find(id).Class(), "Gtk.Misc"))
				throw new EditException("The element has no alignment");
			SetProperty(id, "Xalign", side == "Left" ? "0" : side == "Right" ? "1" : "0.5", side == "Center");
		}

		/// <summary>Whether a written text is passed to the translation when the window is built.</summary>
		public void SetTranslated(string id, string name, bool translated) => Change(() => {
			var property = Find(id).Property(name) ?? throw new EditException("The property " + name + " is not written, there is no text to translate");
			if(translated)
				property.SetAttribute("translatable", "yes");
			else
				property.RemoveAttribute("translatable");
		});

		/// <summary>Adds a button to a button box, for example to the buttons of a dialog, next to the given one. Returns its name.</summary>
		public string InsertButton(string boxId, string nearId, bool after) => Change(() => {
			var box = Find(boxId);
			if(!Is(box, "Gtk.ButtonBox"))
				throw new EditException(boxId + " is not a button box");
			var neighbour = nearId == null ? null : ChildOf(Find(nearId));
			if(neighbour != null && neighbour.ParentNode != box)
				throw new EditException(nearId + " is not in " + boxId);
			int position = neighbour == null ? after ? Slots(box).Count : 0 : Slots(box).IndexOf(neighbour) + (after ? 1 : 0);
			var child = Markup.New(Root, "child");
			child.AppendChild(Create("Gtk.Button", out var button));
			if(((XmlElement)box.ParentNode).GetAttribute("internal-child") == "ActionArea")
				Write(button, "ResponseId", "0");
			Attach(child, box.Id(), Place.Inside);
			MoveTo(child, position);
			if(neighbour?["packing"]?.Value("Secondary") is string secondary)
				Pack(child, "Secondary", secondary);
			Write(box, "Size", Slots(box).Count.ToString(CultureInfo.InvariantCulture));
			// A dialog counts its buttons too, without the help button
			if(((XmlElement)box.ParentNode).GetAttribute("internal-child") == "ActionArea" && box.ParentNode.ParentNode is XmlElement dialog && Is(dialog, "Gtk.Dialog"))
				Write(dialog, "Buttons", Slots(box).Count(c => c["widget"]?.Value("StockId") != "gtk-help").ToString(CultureInfo.InvariantCulture));
			return button.Id();
		});

		private void Pack(XmlElement child, string name, string value)
		{
			if(child["packing"] == null)
				Markup.InsertAfter(child, Markup.New(child, "packing"), child["widget"]);
			Write(child["packing"], name, value);
		}

		/// <summary>Deletes a page of a notebook together with its title.</summary>
		public void DeletePage(string notebookId, int index) => Change(() => {
			var notebook = Find(notebookId);
			if(!Is(notebook, "Gtk.Notebook"))
				throw new EditException(notebookId + " is not a notebook");
			var pages = EmptySlot.Children(notebook);
			if(index < 0 || index >= pages.Count)
				throw new EditException("There is no such page");
			var page = pages[index];
			// An element and then its empty page are deleted one after another
			if(page["widget"] != null)
				Remove(Whole(page));
			if(EmptySlot.Children(notebook).Count == pages.Count)
				DeleteEmpty(Slot(notebookId + "/" + index));
			int current = Number(notebook, "CurrentPage", 0), count = EmptySlot.Children(notebook).Count;
			if(current >= count && current > 0)
				Write(notebook, "CurrentPage", Math.Max(0, count - 1).ToString(CultureInfo.InvariantCulture));
		});
	}
}

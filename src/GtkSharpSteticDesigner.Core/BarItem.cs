using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// A button or a separator of a toolbar, a menu, an item or a separator of a menu bar. Stetic keeps them as references to actions, which have no place
	/// of their own in the tree of controls. The name of an item consists of the bar name and the indexes on the way to it: "toolbar1#0", "menubar1#0.2".
	/// A number sign never occurs in element names.
	/// </summary>
	public sealed class BarItem
	{
		public string Id { get; private set; }
		/// <summary>The number among the items of the same menu or bar.</summary>
		public int Index { get; private set; }
		/// <summary>The reference in the toolbar or the menu.</summary>
		public XmlElement Node { get; private set; }
		/// <summary>The markup of the action. Null for a separator and for a reference to an action that does not exist.</summary>
		public XmlElement Action { get; private set; }
		/// <summary>The group of the project the action is taken from, null if it belongs to the view.</summary>
		public string SharedGroup { get; private set; }
		/// <summary>The items of a submenu.</summary>
		public IReadOnlyList<BarItem> Children { get; private set; }

		public bool IsSeparator => Node.GetAttribute("type") == "Separator";
		public string ActionName => Node.GetAttribute("action");
		public string Type => IsSeparator ? "" : "Gtk." + (Kind == "Toggle" ? "ToggleAction" : Kind == "Radio" ? "RadioAction" : "Action");
		private string Kind => Action?.Value("Type");

		public static bool IsItem(string id) => id != null && id.Contains("#");
		/// <summary>The place in an open menu that adds an item to the submenu of this one. It is only on the picture.</summary>
		public static string NewItemIn(string id) => id + "+";
		/// <summary>The item whose submenu gets the new item, null if the name is not such a place.</summary>
		public static string MenuOfNewItem(string id) => IsItem(id) && id.EndsWith("+") ? id.Substring(0, id.Length - 1) : null;
		public static string BarOf(string id) => id.Substring(0, id.IndexOf('#'));

		/// <summary>The list of the items of a toolbar or a menu bar, null for other elements.</summary>
		internal static XmlElement List(XmlElement widget) => widget.Elements("node").FirstOrDefault(n => n.GetAttribute("type") == "Toolbar" || n.GetAttribute("type") == "Menubar");
		public static bool IsBar(XmlElement widget) => widget != null && widget.LocalName == "widget" && List(widget) != null;
		public static bool IsMenuBar(XmlElement widget) => IsBar(widget) && List(widget).GetAttribute("type") == "Menubar";

		/// <summary>The items of the bar itself; those of submenus are their children.</summary>
		public static IReadOnlyList<BarItem> Of(XmlElement widget)
		{
			var list = widget == null || widget.LocalName != "widget" ? null : List(widget);
			if(list == null)
				return new BarItem[0];
			var view = widget;
			while(view.ParentNode is XmlElement parent && parent.LocalName != "stetic-interface")
				view = parent;
			return Read(view, list, widget.Id() + "#");
		}

		/// <summary>The items of the bar and of all its submenus, each menu before its items.</summary>
		public static IEnumerable<BarItem> All(XmlElement widget) => Of(widget).SelectMany(i => i.WithChildren());

		private IEnumerable<BarItem> WithChildren() => new[] { this }.Concat(Children.SelectMany(c => c.WithChildren()));

		private static IReadOnlyList<BarItem> Read(XmlElement view, XmlElement list, string prefix) =>
			list.Elements("node").Select((node, i) => {
				var item = new BarItem { Id = prefix + i.ToString(CultureInfo.InvariantCulture), Index = i, Node = node };
				item.Children = Read(view, node, item.Id + ".");
				if(item.ActionName.Length == 0)
					return item;
				item.Action = Find(view, item.ActionName);
				if(item.Action == null && view.ParentNode is XmlElement project)
					item.SharedGroup = ((item.Action = Find(project, item.ActionName))?.ParentNode as XmlElement)?.GetAttribute("name");
				return item;
			}).ToList();

		private static XmlElement Find(XmlElement owner, string action) =>
			owner.Elements("action-group").SelectMany(g => g.Elements("action")).FirstOrDefault(a => a.Id() == action);
	}
}

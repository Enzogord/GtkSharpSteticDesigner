using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// A button or a separator of a toolbar. Stetic keeps buttons as references to actions, which have no place of their own in the tree of controls.
	/// The name of an item consists of the toolbar name and an index: "toolbar1#0". A number sign never occurs in element names.
	/// </summary>
	public sealed class BarItem
	{
		public string Id { get; private set; }
		public int Index { get; private set; }
		/// <summary>The reference in the toolbar.</summary>
		public XmlElement Node { get; private set; }
		/// <summary>The markup of the action. Null for a separator and for a reference to an action that does not exist.</summary>
		public XmlElement Action { get; private set; }
		/// <summary>The group of the project the action is taken from, null if it belongs to the view.</summary>
		public string SharedGroup { get; private set; }

		public bool IsSeparator => Node.GetAttribute("type") == "Separator";
		public string ActionName => Node.GetAttribute("action");
		public string Type => IsSeparator ? "" : "Gtk." + (Kind == "Toggle" ? "ToggleAction" : Kind == "Radio" ? "RadioAction" : "Action");
		private string Kind => Action?.Value("Type");

		public static bool IsItem(string id) => id != null && id.Contains("#");
		public static string BarOf(string id) => id.Substring(0, id.IndexOf('#'));

		/// <summary>The list of the items of a toolbar, null for other elements.</summary>
		internal static XmlElement List(XmlElement widget) => widget.Elements("node").FirstOrDefault(n => n.GetAttribute("type") == "Toolbar");
		public static bool IsBar(XmlElement widget) => widget != null && widget.LocalName == "widget" && List(widget) != null;

		public static IReadOnlyList<BarItem> Of(XmlElement widget)
		{
			var nodes = List(widget)?.Elements("node").ToList();
			if(nodes == null || nodes.Count == 0)
				return new BarItem[0];
			var view = widget;
			while(view.ParentNode is XmlElement parent && parent.LocalName != "stetic-interface")
				view = parent;
			return nodes.Select((node, i) => {
				var item = new BarItem { Id = widget.Id() + "#" + i.ToString(CultureInfo.InvariantCulture), Index = i, Node = node };
				if(item.ActionName.Length == 0)
					return item;
				item.Action = Find(view, item.ActionName);
				if(item.Action == null && view.ParentNode is XmlElement project)
					item.SharedGroup = ((item.Action = Find(project, item.ActionName))?.ParentNode as XmlElement)?.GetAttribute("name");
				return item;
			}).ToList();
		}

		private static XmlElement Find(XmlElement owner, string action) =>
			owner.Elements("action-group").SelectMany(g => g.Elements("action")).FirstOrDefault(a => a.Id() == action);
	}
}

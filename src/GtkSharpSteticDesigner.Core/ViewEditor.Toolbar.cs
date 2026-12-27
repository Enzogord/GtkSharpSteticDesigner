using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Buttons of toolbars, menus of menu bars, and their separators.</summary>
	public sealed partial class ViewEditor
	{
		private const string NewButtonText = "New button";

		private static bool IsAction(XmlElement element) => element.LocalName == "action";

		private BarItem Item(string id) =>
			BarItem.All(Find(BarItem.BarOf(id))).FirstOrDefault(i => i.Id == id) ?? throw new EditException("There is no element " + id);

		/// <summary>The action of a button, if it can be changed in this view.</summary>
		private XmlElement OwnAction(string id)
		{
			var item = Item(id);
			if(item.IsSeparator)
				throw new EditException("A separator has no properties");
			if(item.Action == null)
				throw new EditException("There is no action " + item.ActionName);
			if(item.SharedGroup != null)
				throw new EditException("The action " + item.ActionName + " belongs to the group " + item.SharedGroup + " shared by the views of the project, it cannot be changed here");
			return item.Action;
		}

		/// <summary>The toolbar the target belongs to: the toolbar itself, its item or its empty place. Null for other elements.</summary>
		private XmlElement BarAt(string targetId)
		{
			var widget = Find(BarItem.IsItem(targetId) ? BarItem.BarOf(targetId) : EmptySlot.IsSlot(targetId) ? EmptySlot.ContainerOf(targetId) : targetId);
			return BarItem.IsBar(widget) ? widget : null;
		}

		/// <summary>A control cannot get into a toolbar, and next to it is not what was asked for.</summary>
		private void CheckNotInBar(string targetId, Place place)
		{
			if((place == Place.Auto || place == Place.Inside || BarItem.IsItem(targetId)) && BarAt(targetId) is XmlElement bar)
				throw new EditException((BarItem.IsMenuBar(bar) ? "The menu bar " : "The toolbar ") + bar.Id() + " holds only its own items. Add them with \"Add button\" or \"Add menu\" of its context menu");
		}

		/// <summary>
		/// Adds an item with an action or a separator: after the given item, at the end of the bar, or at the end of the submenu of the item if "inside".
		/// The action is new unless its name is given. Returns the name of the new item.
		/// </summary>
		public string AddBarItem(string targetId, bool isSeparator, bool inside = false, string actionName = null) => Change(() => {
			var bar = BarAt(targetId) ?? throw new EditException("Items can be added only to a toolbar or a menu bar");
			var list = BarItem.List(bar);
			int index = int.MaxValue;
			if(BarItem.IsItem(targetId)) {
				var item = Item(targetId);
				if(inside) {
					if(!BarItem.IsMenuBar(bar) || item.IsSeparator)
						throw new EditException("Only an item of a menu can have a submenu");
					list = item.Node;
				} else {
					list = (XmlElement)item.Node.ParentNode;
					index = item.Index + 1;
				}
			}
			if(isSeparator && list.GetAttribute("type") == "Menubar")
				throw new EditException("A separator goes into a menu, not onto the menu bar itself");
			var node = Markup.New(Root, "node", "type", isSeparator ? "Separator" : "Toolitem");
			if(!isSeparator) {
				if(actionName != null && !ActionGroups().Any(g => g.Actions.Contains(actionName)))
					throw new EditException("There is no action " + actionName);
				node.SetAttribute("action", actionName ?? NewAction(list.GetAttribute("type") == "Menubar" ? "New menu" : BarItem.IsMenuBar(bar) ? "New item" : NewButtonText).Id());
			}
			return Insert(bar, list, node, index);
		});

		/// <summary>A group of actions of the view or one shared by the views of the project.</summary>
		public sealed class ActionGroup
		{
			public string Name;
			public bool IsShared;
			public IReadOnlyList<string> Actions;
		}

		public IReadOnlyList<ActionGroup> ActionGroups()
		{
			ActionGroup Read(XmlElement group, bool isShared) => new ActionGroup { Name = group.GetAttribute("name"), IsShared = isShared, Actions = group.Elements("action").Select(a => a.Id()).ToList() };
			return Root.Elements("action-group").Select(g => Read(g, false)).Concat(document.SharedGroups.Select(g => Read(g, true))).ToList();
		}

		/// <summary>The group of the view that has the action of the item, null for shared actions.</summary>
		public string ActionGroupOf(string itemId) => Item(itemId).Action is XmlElement action && Item(itemId).SharedGroup == null ? ((XmlElement)action.ParentNode).GetAttribute("name") : null;

		/// <summary>Moves the action of an item to another group of the view, which is created if there is none with the name.</summary>
		public void SetActionGroup(string itemId, string name) => Change(() => {
			var action = OwnAction(itemId);
			var old = (XmlElement)action.ParentNode;
			if(old.GetAttribute("name") == name)
				return;
			CheckIdentifier(name);
			if(document.SharedGroups.Any(g => g.GetAttribute("name") == name))
				throw new EditException("The group " + name + " is shared by the views of the project, it cannot be changed here");
			var group = Root.Elements("action-group").FirstOrDefault(g => g.GetAttribute("name") == name);
			if(group == null)
				Markup.InsertAfter(Root, group = Markup.New(Root, "action-group", "name", name), Root.Elements("action-group").Last());
			Markup.Remove(action);
			Markup.Insert(group, action, null);
		});

		/// <summary>The type of a node follows its place: a menu is an item with a submenu or on the menu bar itself.</summary>
		private static void Retype(XmlElement node)
		{
			if(node.GetAttribute("type") == "Separator" || node.GetAttribute("type") == "Menubar" || node.GetAttribute("type") == "Toolbar")
				return;
			string holder = ((XmlElement)node.ParentNode).GetAttribute("type");
			node.SetAttribute("type", holder == "Toolbar" ? "Toolitem" : holder == "Menubar" || node.Elements("node").Any() ? "Menu" : "Menuitem");
		}

		private static string Insert(XmlElement bar, XmlElement list, XmlElement node, int index)
		{
			Markup.Insert(list, node, list.Elements("node").ElementAtOrDefault(index));
			Retype(node);
			if(list.GetAttribute("type") == "Menuitem")
				Retype(list);
			return BarItem.All(bar).First(i => i.Node == node).Id;
		}

		/// <summary>Takes a node out of its list. A submenu without items becomes an ordinary item.</summary>
		private static void Take(XmlElement node)
		{
			var list = (XmlElement)node.ParentNode;
			Markup.Remove(node);
			if(list.GetAttribute("type") == "Menu")
				Retype(list);
		}

		private XmlElement NewAction(string text)
		{
			var group = Root.Elements("action-group").FirstOrDefault();
			if(group == null)
				Markup.InsertAfter(Root, group = Markup.New(Root, "action-group", "name", "Default"), null);
			var action = Markup.New(Root, "action", "id", "");
			Markup.Insert(group, action, null);
			Write(action, "Type", "Action");
			Write(action, "Label", text);
			Write(action, "ShortLabel", text);
			action.SetAttribute("id", FreeName(DefaultName(action), action));
			return action;
		}

		/// <summary>The name that Stetic itself gives to an action by its icon or text.</summary>
		private static string DefaultName(XmlElement action)
		{
			string stock = action.Value("StockId") ?? "", label = action.Value("Label") ?? "";
			foreach(var prefix in new[] { "gtk-", "gnome-stock-" })
				if(stock.StartsWith(prefix, StringComparison.Ordinal))
					return Identifier(stock.Substring(prefix.Length));
			return label.Length > 0 ? Identifier(label) : stock.Length > 0 ? Identifier(stock) : "Action";
		}

		private static string Identifier(string text)
		{
			var result = new StringBuilder();
			bool starts = false;
			foreach(char letter in text) {
				if(letter == '_' || letter > 127)
					continue;
				if(!char.IsLetterOrDigit(letter)) {
					starts = true;
					continue;
				}
				result.Append(starts ? char.ToUpperInvariant(letter) : letter);
				starts = false;
			}
			// The original does not check that a name cannot begin with a digit
			return (result.Length > 0 && char.IsDigit(result[0]) ? "_" : "") + result + "Action";
		}

		private string FreeName(string name, XmlElement owner)
		{
			var others = Root.SelectNodes("descendant-or-self::widget | descendant::action").OfType<XmlElement>().Where(e => e != owner).Select(e => e.Id()).ToList();
			if(!others.Contains(name))
				return name;
			return name + (others.Where(o => WithoutNumber(o) == name && o.Length > name.Length && o.Length - name.Length < 9).Select(o => int.Parse(o.Substring(name.Length), CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max() + 1).ToString(CultureInfo.InvariantCulture);
		}

		/// <summary>
		/// Changes a property of an action. The name of a new action follows its text or icon as in the original, but once it is saved, the code of the user may already refer to it.
		/// </summary>
		private void ChangeAction(XmlElement action, string name, string value)
		{
			string before = DefaultName(action), oldLabel = action.Value("Label");
			bool isNew = !view.SavedMarkup.Contains("<action id=\"" + action.Id() + "\"");
			if(value == null)
				Erase(action, name);
			else
				Write(action, name, value);
			if(name == "Type") {
				if(value == null)
					Write(action, name, value = "Action");
				if(value == "Radio")
					Write(action, "Group", Root.SelectNodes("descendant::action").OfType<XmlElement>().Where(a => a != action).Select(a => a.Value("Group")).LastOrDefault(g => !string.IsNullOrEmpty(g)) ?? "group1");
				else
					Erase(action, "Group", "Value");
				if(value == "Action")
					Erase(action, "Active", "DrawAsRadio");
				else
					foreach(var state in new[] { "DrawAsRadio", "Active" }.Where(s => action.Property(s) == null))
						Write(action, state, "False");
				if(value == "Radio" && action.Property("Value") == null)
					Write(action, "Value", "0");
			}
			// A toolbar shows the short text, which is the same until it is changed on its own
			if(name == "Label" && action.Property("ShortLabel") != null && action.Value("ShortLabel") == oldLabel)
				if(value == null)
					Erase(action, "ShortLabel");
				else
					Write(action, "ShortLabel", value);
			string wanted = DefaultName(action);
			if(isNew && wanted != before && (action.Id() == before || WithoutNumber(action.Id()) == before))
				RenameAction(action, FreeName(wanted, action));
		}

		private void RenameAction(XmlElement action, string name)
		{
			string old = action.Id();
			action.SetAttribute("id", name);
			names.Rename(old, name, false);
			foreach(var node in Root.SelectNodes("descendant::node").OfType<XmlElement>().Where(n => n.GetAttribute("action") == old))
				node.SetAttribute("action", name);
		}

		/// <summary>The action goes together with its last button: nothing else shows it, and it could not be deleted later.</summary>
		private void DeleteItem(string id)
		{
			var item = Item(id);
			var gone = new[] { item }.Concat(Descendants(item)).Where(i => i.Action != null && i.SharedGroup == null).ToList();
			Take(item.Node);
			var used = new HashSet<string>(Root.SelectNodes("descendant::node").OfType<XmlElement>().Select(n => n.GetAttribute("action")));
			foreach(var action in gone.Where(i => !used.Contains(i.ActionName)).Select(i => i.Action).Distinct().ToList())
				Markup.Remove(action);
		}

		private static IEnumerable<BarItem> Descendants(BarItem item) => item.Children.SelectMany(c => new[] { c }.Concat(Descendants(c)));

		private string MoveItemTo(string id, XmlElement bar, XmlElement list, int index)
		{
			var item = Item(id);
			if(list == item.Node || Descendants(item).Any(i => i.Node == list))
				throw new EditException("A menu cannot be moved into itself");
			if(!BarItem.IsMenuBar(bar) && item.Children.Count > 0)
				throw new EditException("A toolbar cannot hold a menu with items");
			if(item.IsSeparator && list.GetAttribute("type") == "Menubar")
				throw new EditException("A separator goes into a menu, not onto the menu bar itself");
			Take(item.Node);
			return Insert(bar, list, item.Node, index);
		}

		private string MoveItemBy(string id, int delta) => MoveItemTo(id, Find(BarItem.BarOf(id)), (XmlElement)Item(id).Node.ParentNode, Math.Max(0, Item(id).Index + delta));

		private string MoveItem(string id, string targetId, Place place)
		{
			var bar = BarAt(targetId) ?? throw new EditException("An item of a toolbar or a menu can be moved only to a toolbar or a menu bar");
			if(!BarItem.IsItem(targetId))
				return MoveItemTo(id, bar, BarItem.List(bar), int.MaxValue);
			var target = Item(targetId);
			// Into a menu: an item with a submenu takes what is dropped onto it
			if(place == Place.Inside && BarItem.IsMenuBar(bar) && !target.IsSeparator && target.Node != Item(id).Node)
				return MoveItemTo(id, bar, target.Node, int.MaxValue);
			var list = (XmlElement)target.Node.ParentNode;
			int index = target.Index + (place == Place.Before ? 0 : 1);
			// The places after the item shift when it is taken out
			if(Item(id).Node.ParentNode == list && Item(id).Index < index)
				index--;
			return MoveItemTo(id, bar, list, index);
		}
	}
}

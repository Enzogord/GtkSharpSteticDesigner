using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Buttons and separators of toolbars.</summary>
	public sealed partial class ViewEditor
	{
		private const string NewButtonText = "New button";

		private static bool IsAction(XmlElement element) => element.LocalName == "action";

		private BarItem Item(string id) =>
			BarItem.Of(Find(BarItem.BarOf(id))).FirstOrDefault(i => i.Id == id) ?? throw new EditException("There is no element " + id);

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
				throw new EditException("The toolbar " + bar.Id() + " holds only its own buttons. Use \"Add button\" in its context menu");
		}

		/// <summary>Adds a button with an action of its own or a separator after the given item, or at the end of the toolbar. Returns the name of the new item.</summary>
		public string AddBarItem(string targetId, bool isSeparator) => Change(() => {
			var bar = BarAt(targetId) ?? throw new EditException("Buttons can be added only to a toolbar");
			var node = Markup.New(Root, "node", "type", isSeparator ? "Separator" : "Toolitem");
			if(!isSeparator)
				node.SetAttribute("action", NewAction().Id());
			return Insert(bar, node, BarItem.IsItem(targetId) ? Item(targetId).Index + 1 : int.MaxValue);
		});

		private static string Insert(XmlElement bar, XmlElement node, int index)
		{
			var list = BarItem.List(bar);
			Markup.Insert(list, node, list.Elements("node").ElementAtOrDefault(index));
			return BarItem.Of(bar).First(i => i.Node == node).Id;
		}

		private XmlElement NewAction()
		{
			var group = Root.Elements("action-group").FirstOrDefault();
			if(group == null)
				Markup.InsertAfter(Root, group = Markup.New(Root, "action-group", "name", "Default"), null);
			var action = Markup.New(Root, "action", "id", "");
			Markup.Insert(group, action, null);
			Write(action, "Type", "Action");
			Write(action, "Label", NewButtonText);
			Write(action, "ShortLabel", NewButtonText);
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
			Markup.Remove(item.Node);
			if(item.Action != null && item.SharedGroup == null && Root.SelectNodes("descendant::node").OfType<XmlElement>().All(n => n.GetAttribute("action") != item.ActionName))
				Markup.Remove(item.Action);
		}

		private string MoveItemTo(string id, XmlElement bar, int index)
		{
			var node = Item(id).Node;
			Markup.Remove(node);
			return Insert(bar, node, index);
		}

		private string MoveItemBy(string id, int delta) => MoveItemTo(id, Find(BarItem.BarOf(id)), Math.Max(0, Item(id).Index + delta));

		private string MoveItem(string id, string targetId, Place place)
		{
			var bar = BarAt(targetId) ?? throw new EditException("A button of a toolbar can be moved only to a toolbar");
			if(!BarItem.IsItem(targetId))
				return MoveItemTo(id, bar, int.MaxValue);
			int index = Item(targetId).Index + (place == Place.Before ? 0 : 1);
			// The places after the item shift when it is taken out
			if(bar.Id() == BarItem.BarOf(id) && Item(id).Index < index)
				index--;
			return MoveItemTo(id, bar, index);
		}
	}
}

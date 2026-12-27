using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>What the context menu can do with the selected element.</summary>
	public sealed partial class DesignerModel
	{
		private bool IsSelectedElement => Selected != null && !Selected.IsEmpty && Selected.Item == null && Selected.Markup != null && ready != null;

		public bool IsSelected(string baseClass) => IsSelectedElement && ready.Catalog.Is(Selected.Type, baseClass);

		/// <summary>The containers of the selected element from the nearest one to the view.</summary>
		public IReadOnlyList<ElementNode> SelectedParents
		{
			get {
				var result = new List<ElementNode>();
				for(var node = Selected; Root != null && node != null && node != Root;) {
					node = Root.All().FirstOrDefault(n => n.Children.Contains(node));
					if(node != null)
						result.Add(node);
				}
				return result;
			}
		}

		/// <summary>An option of the packing of the selected element, null if it has no such one. See ViewEditor.Option.</summary>
		public bool? SelectedOption(string name)
		{
			if(!IsSelectedElement || CurrentView == null)
				return null;
			if(!project.Editors.TryGetValue(CurrentView, out var editor))
				editor = new ViewEditor(document, document.FindView(CurrentView), ready.Catalog, ready.Conventions);
			return editor.Option(Selected.Id, name);
		}

		/// <summary>The notebook and the page that the selection is or is in: its number among the pages. Null without a notebook.</summary>
		public Tuple<string, int> SelectedPage
		{
			get {
				if(Selected == null || Root == null || ready == null)
					return null;
				var path = new[] { Selected }.Concat(SelectedParents).ToList();
				int book = path.FindIndex(n => !n.IsEmpty && n.Item == null && ready.Catalog.Is(n.Type, "Gtk.Notebook"));
				if(book < 0)
					return null;
				var pages = PagesOf(path[book]);
				// The notebook itself shows its current page. A title of a tab belongs to the page before it
				int index = book == 0 ? int.TryParse(path[0].Markup.Value("CurrentPage"), out int current) ? current : 0 : pages.IndexOf(path[book - 1].Id);
				if(index < 0)
					index = TitlePage(path[book].Markup, path[book - 1].Id);
				return Tuple.Create(path[book].Id, Math.Max(0, Math.Min(index, pages.Count - 1)));
			}
		}

		private static int TitlePage(XmlElement notebook, string title)
		{
			int index = -1;
			foreach(var child in notebook.Elements("child").Where(c => !c.HasAttribute("internal-child"))) {
				if(child["packing"]?.Value("type") == null)
					index++;
				else if(child["widget"]?.Id() == title)
					break;
			}
			return index;
		}

		/// <summary>The elements or the empty slots of the pages of a notebook.</summary>
		private static List<string> PagesOf(ElementNode notebook) =>
			EmptySlot.Children(notebook.Markup).Select((c, i) => c["widget"]?.Id() ?? notebook.Id + "/" + i).ToList();

		/// <summary>The element of the page of the selected notebook, null if there is no such page.</summary>
		public string PageElement(int offset)
		{
			if(!(SelectedPage is Tuple<string, int> page))
				return null;
			var pages = PagesOf(Root.All().First(n => n.Id == page.Item1));
			int index = page.Item2 + offset;
			return index >= 0 && index < pages.Count ? pages[index] : null;
		}

		/// <summary>The button box for a new button and the button next to which it goes: of the selection or of the dialog.</summary>
		public Tuple<string, string> SelectedButtonBox
		{
			get {
				if(!IsSelectedElement)
					return null;
				if(ready.Catalog.Is(Selected.Type, "Gtk.ButtonBox"))
					return Tuple.Create(Selected.Id, (string)null);
				var parent = SelectedParents.FirstOrDefault();
				if(parent != null && ready.Catalog.Is(parent.Type, "Gtk.ButtonBox"))
					return Tuple.Create(parent.Id, Selected.Id);
				if(Selected == Root && ready.Catalog.Is(Root.Type, "Gtk.Dialog")) {
					var area = Root.All().FirstOrDefault(n => n.Markup?.ParentNode is XmlElement child && child.GetAttribute("internal-child") == "ActionArea");
					return area == null ? null : Tuple.Create(area.Id, (string)null);
				}
				return null;
			}
		}
	}
}

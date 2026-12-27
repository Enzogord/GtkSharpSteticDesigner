using System.IO;
using System.Linq;
using System.Xml;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class MenuBarTests
	{
		private const string View = "Sample.View";
		private SteticDocument document;
		private TypeCatalog catalog;
		private ViewEditor editor;
		private string bar;

		[SetUp]
		public void SetUp()
		{
			document = SteticDocument.Parse("<stetic-interface><widget class=\"Gtk.Bin\" id=\"Sample.View\" design-size=\"400 300\"><property name=\"MemberName\" /><child>"
				+ "<widget class=\"Gtk.VBox\" id=\"box\"><property name=\"MemberName\" /><child><placeholder /></child></widget></child></widget></stetic-interface>");
			// The snapshot of the sample has no menu bars
			string gtk = SteticProject.FindGtk();
			catalog = new AssemblyTypeCatalog(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => System.IO.Path.Combine(gtk, n + ".dll")).ToArray(), new string[0], new string[0]);
			editor = new ViewEditor(document, document.FindView(View), catalog, new Conventions(document, catalog));
			bar = editor.Add("Gtk.MenuBar", "box", Place.Inside);
		}

		[TearDown]
		public void TearDown() => (catalog as System.IDisposable)?.Dispose();

		private XmlElement Bar => editor.Find(bar);
		private string Tree() => string.Join(" ", BarItem.Of(Bar).Select(Text));
		private static string Text(BarItem item) => item.Node.GetAttribute("type") + (item.Children.Count == 0 ? "" : "(" + string.Join(" ", item.Children.Select(Text)) + ")");

		[Test]
		public void MenusAndSubmenusAreEdited()
		{
			string file = editor.AddBarItem(bar, false), open = editor.AddBarItem(file, false, true);
			editor.AddBarItem(open, true);
			string save = editor.AddBarItem(open, false);
			Assert.That(Tree(), Is.EqualTo("Menu(Menuitem Menuitem Separator)"));
			string recent = editor.AddBarItem(save, false, true);
			Assert.That(Tree(), Is.EqualTo("Menu(Menuitem Menu(Menuitem) Separator)"));
			Assert.That(ViewCodeGenerator.Generate(document.FindView(View).Element, catalog).Code, Does.Contain("<menubar name=").And.Contain("<menu name="));

			editor.Delete(recent);
			Assert.That(Tree(), Is.EqualTo("Menu(Menuitem Menuitem Separator)"), "a menu without items is an item again");
			Assert.That(() => editor.AddBarItem(bar, true), Throws.TypeOf<EditException>());
			editor.Delete(file);
			Assert.That(Tree(), Is.Empty);
			Assert.That(document.FindView(View).Element.SelectNodes("descendant::action").Count, Is.Zero, "actions of the deleted items go with them");
		}

		[Test]
		public async System.Threading.Tasks.Task MenusAreOnThePictureAndAreSelectedThere()
		{
			using(var temp = new TempProject()) {
				string file = temp.File("gui.stetic");
				document.Views[0].Element.OwnerDocument.Save(file);
				using(var model = new App.DesignerModel(new RenderClient(Paths.Renderer), (path, solution) => SteticProject.Open(path, solution).Catalog)) {
					await model.OpenAsync(file);
					await model.ShowAsync(View);
					Assert.That(model.Error, Is.Empty);
					var box = model.Root.All().First(n => n.Id == "box");
					Assert.That(box.Children, Is.Not.Empty);
					await model.EditAsync(e => e.Add("Gtk.MenuBar", "box/0", Place.Inside));
					const string menubar = "menubar1";
					await model.SelectAsync(menubar);
					Assert.That(model.Root.All().Select(n => n.Caption), Has.Some.EqualTo("New menu"), model.Error);
					Assert.That(model.Picture.Elements.Select(e => e.Id), Has.Some.EqualTo(menubar + "/0"));
					Assert.That(model.IsMenuSelected, Is.True);
					Assert.That(await model.AddToBarAsync(false, false), Is.True, model.Error);
					Assert.That(model.Picture.Elements.Select(e => e.Id), Has.Some.EqualTo(menubar + "#0"));
					await model.SelectAsync(menubar + "#0");
					Assert.That(model.Picture.Elements.Select(e => e.Id), Has.Some.EqualTo(menubar + "#0+"), "an empty menu is open with a place for an item");
					Assert.That(await model.AddToMenuAsync(menubar + "#0"), Is.True, model.Error);
					Assert.That(model.Root.All().Select(n => n.Id), Has.Some.EqualTo(menubar + "#0.0"));
					await model.SelectAsync(menubar + "#0");
					var item = model.Picture.Elements.Single(e => e.Id == menubar + "#0.0");
					var top = model.Picture.Elements.Single(e => e.Id == menubar + "#0");
					Assert.That(item.Y, Is.GreaterThanOrEqualTo(top.Y + top.Height), "the menu opens below its name");
					Assert.That(model.Picture.ElementAt(item.X + 2, item.Y + 2), Is.EqualTo(menubar + "#0.0"));
					await model.SelectAsync(menubar + "#0.0");
					Assert.That(await model.AddToBarAsync(true), Is.True, model.Error);
					await model.SelectAsync(menubar + "#0.0");
					Assert.That(await model.AddToBarAsync(false, true), Is.True, model.Error);
					Assert.That(model.Picture.Elements.Single(e => e.Id == menubar + "#0.0.0").X, Is.GreaterThan(item.X), "a submenu opens to the side");
					var shown = System.Environment.GetEnvironmentVariable("MENU_PICTURE");
					if(shown != null)
						File.WriteAllBytes(shown, model.Picture.Png);
					Assert.That(model.SelectedActionGroups.Single().Actions.Count, Is.EqualTo(3));
					Assert.That(model.Details.Single(d => d.Name == "ActionGroup").Value, Is.EqualTo("Default"));
					await model.SelectAsync("box");
					Assert.That(model.Picture.Elements.Select(e => e.Id), Has.None.Contains("#0."), "another selection closes the menu");
				}
			}
		}

		[Test]
		public void ItemsMoveBetweenMenusAndActionsBetweenGroups()
		{
			string file = editor.AddBarItem(bar, false), edit = editor.AddBarItem(bar, false), item = editor.AddBarItem(file, false, true);
			editor.Move(item, edit, Place.Inside);
			Assert.That(Tree(), Is.EqualTo("Menu Menu(Menuitem)"));
			Assert.That(() => editor.Move(edit, bar + "#1.0", Place.Inside), Throws.TypeOf<EditException>());

			editor.SetActionGroup(file, "Files");
			Assert.That(editor.ActionGroupOf(file), Is.EqualTo("Files"));
			Assert.That(editor.ActionGroups().Select(g => g.Name), Is.EqualTo(new[] { "Default", "Files" }));
			string action = editor.ActionGroups()[1].Actions.Single();
			editor.AddBarItem(edit, false, true, action);
			Assert.That(BarItem.Of(Bar)[1].Children.Last().ActionName, Is.EqualTo(action));
			Assert.That(() => editor.AddBarItem(edit, false, true, "missing"), Throws.TypeOf<EditException>());
		}
	}
}

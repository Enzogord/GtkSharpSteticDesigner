using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The tools of an agent that repeat the actions of the window on views and files.</summary>
	public partial class SolutionTests
	{
		[Test]
		public async Task AgentRenamesAndDeletesViewsOnlyWithPermission()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			await model.ShowAsync("Lib.Second");
			Assert.That(await AskError("rename_view", "view", "Lib.Panel", "new_name", "Board"), Does.Contain("not allowed"));
			Assert.That(await AskError("delete_view", "view", "App.Other"), Does.Contain("not allowed"));
			model.AgentMaySave = true;
			await EditByAgent("Lib.Panel", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "New"));
			Assert.That(await AskError("rename_view", "view", "Lib.Panel", "new_name", "Board"), Does.Contain("Save the changes first"));
			await Ask("save");

			Assert.That(await Ask("rename_view", "view", "Lib.Panel", "new_name", "Board"), Does.Contain("is now Lib.Board").And.Contain("Board.cs"));
			Assert.That(File.Exists(InLib("Board.cs")));
			Assert.That(model.CurrentView, Is.EqualTo("Lib.Second"), "the user looks at the same view");

			Assert.That(await AskError("delete_view", "view", "Lib.Board"), Does.Contain("is used").And.Contain("App.First"));
			Assert.That(await Ask("delete_view", "view", "App.Other"), Does.Contain("is deleted").And.Contain("Other.cs"));
			Assert.That(File.Exists(InApp("Other.cs")), Is.False);
			Assert.That(model.ViewItems.Select(i => i.Id), Does.Not.Contain("App.Other"));
		}

		[Test]
		public async Task AgentWritesOutdatedCode()
		{
			WriteCode();
			string good = File.ReadAllText(AppCode("App.Other"));
			File.WriteAllText(AppCode("App.Other"), good.Replace("\"Other\"", "\"By hand\""));
			await model.OpenAsync(Solution);
			// The window does this after opening
			var remembered = model.RememberCodeAsync();
			var views = new object[] { "App.Other", "App.Third" };
			Assert.That(await AskError("update_code", "views", views), Does.Contain("not allowed"));
			model.AgentMaySave = true;
			Assert.That(await Ask("list_views"), Does.Contain("App.Other (App) code differs from markup"));
			Assert.That(await Ask("update_code", "views", views), Is.EqualTo("App.Other: written\nApp.Third: the code already matches the markup"));
			Assert.That(File.ReadAllText(AppCode("App.Other")), Is.EqualTo(good));
		}

		[Test]
		public async Task AgentSeesGitMarks()
		{
			await CommitGeneratedCodeAsync();
			File.AppendAllText(AppCode("App.First"), "// comment\n");
			await model.OpenAsync(Solution);
			Assert.That(await Ask("list_views", "search", "App.First"), Does.Contain("git: modified"));
		}

		[Test]
		public async Task AgentCopiesAnElementBetweenViewsAndRedoesATask()
		{
			await model.OpenAsync(Solution);
			await EditByAgent("App.Third", "Box", Op("delete", "element", "label1"), Op("add", "type", "Gtk.VBox", "target", "App.Third", "new_name", "box"));
			Assert.That(await EditByAgent("App.Third", "Copy", Op("copy", "from", "App.Other", "element", "label1", "target", "box", "new_name", "copied")), Does.Contain("copy: copied"));
			Assert.That(await Ask("get_structure", "view", "App.Third"), Does.Contain("copied: Gtk.Label \"Other\""));
			Assert.That(await AskError("redo_task", "view", "App.Third"), Does.Contain("no undone task"));
			await Ask("undo_task", "view", "App.Third");
			Assert.That(await Ask("get_structure", "view", "App.Third"), Does.Not.Contain("copied"));
			await Ask("redo_task", "view", "App.Third");
			Assert.That(await Ask("get_structure", "view", "App.Third"), Does.Contain("copied"));
			Assert.That(model.AgentViews.Select(v => v.Id), Is.EqualTo(new[] { "App.Third" }));

			var usual = await new AgentTools(model).CallAsync("get_picture", Args("view", "App.Third", "data", "usual"));
			var empty = await new AgentTools(model).CallAsync("get_picture", Args("view", "App.Third", "data", "everything"));
			Assert.That(usual.Png, Is.Not.Null, usual.Text);
			Assert.That(empty.Png, Is.Not.Null, empty.Text);
			Assert.That(await AskError("get_picture", "view", "App.Third", "data", "much"), Does.Contain("usual, long"));

			await model.ShowAsync("App.Third");
			var shown = await new AgentTools(model) { PreviewLeft = -20000 }.CallAsync("show_view", Args("view", "App.Third", "preview", "usual"));
			Assert.That(shown.IsError, Is.False, shown.Text);
			Assert.That(model.IsPreviewShown);
		}

		[Test]
		public async Task AgentListsAndChangesIcons()
		{
			await model.OpenAsync(Solution);
			Assert.That(await Ask("list_icons", "view", "App.Other", "search", "gtk-add"), Does.Contain("Stock icons").And.Contain("gtk-add").And.Not.Contain("gtk-delete"));
			Assert.That(await AskError("edit_icons", "view", "App.Other", "action", "add", "name", "plus", "image", "stock:gtk-add Menu"), Does.Contain("not allowed"));
			model.AgentMaySave = true;
			await Ask("edit_icons", "view", "App.Other", "action", "add", "name", "plus", "image", "stock:gtk-add Menu");
			Assert.That(await Ask("list_icons", "view", "App.Other"), Does.Contain("plus = stock:gtk-add Menu"));
			await Ask("edit_icons", "view", "App.Other", "action", "rename", "name", "plus", "new_name", "more");
			await Ask("edit_icons", "view", "App.Other", "action", "delete", "name", "more");
			Assert.That(File.ReadAllText(AppStetic), Does.Not.Contain("icon-factory"));

			string picture = Path.Combine(temp.Root, "dot.png");
			File.WriteAllBytes(picture, System.Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
			Assert.That(await Ask("edit_icons", "view", "App.Other", "action", "add_picture", "file", picture), Does.Contain("resource:"));
			Assert.That(File.Exists(InApp(@"icons\dot.png")));
			Assert.That(await Ask("list_icons", "view", "App.Other", "search", "dot"), Does.Contain("resource:"));
		}
	}
}

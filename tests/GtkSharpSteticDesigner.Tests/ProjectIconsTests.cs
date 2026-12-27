using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class ProjectIconsTests
	{
		private const string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <import>\n    <widget-library name=\"gtk-sharp\" />\n  </import>\n"
			+ "  <widget class=\"Gtk.Window\" id=\"App.View\" design-size=\"300 200\">\n    <property name=\"MemberName\" />\n    <property name=\"Icon\">stock:used Menu</property>\n    <child>\n      <placeholder />\n    </child>\n  </widget>\n</stetic-interface>\n";

		private TempProject temp;
		private string file, code;

		[SetUp]
		public void SetUp()
		{
			temp = new TempProject();
			file = temp.File("gui.stetic");
			code = temp.File("generated.cs");
			File.WriteAllText(file, Stetic, new UTF8Encoding(false));
			File.WriteAllText(code, SharedCodeGenerator.Generate(SteticDocument.Load(file)));
		}

		[TearDown]
		public void TearDown() => temp.Dispose();

		[Test]
		public void IconsAreAddedRenamedAndDeleted()
		{
			ProjectIcons.Add(file, "order", "stock:gtk-add Menu").Write();
			ProjectIcons.Add(file, "users", "stock:gtk-open Menu").Write();
			Assert.That(ProjectIcons.List(SteticDocument.Load(file)).Select(i => i.Name + " " + i.Image), Is.EqualTo(new[] { "order stock:gtk-add Menu", "users stock:gtk-open Menu" }));
			Assert.That(File.ReadAllText(file), Does.Contain("  </import>\n  <icon-factory>\n    <icon-set id=\"order\">\n      <source>\n        <property name=\"Image\">stock:gtk-add Menu</property>\n      </source>\n    </icon-set>\n"));
			Assert.That(File.ReadAllText(code), Does.Contain("w1.Add(\"users\""));

			ProjectIcons.Rename(file, "users", "people").Write();
			Assert.That(File.ReadAllText(code), Does.Contain("\"people\"").And.Not.Contain("\"users\""));
			ProjectIcons.Delete(file, "people").Write();
			ProjectIcons.Delete(file, "order").Write();
			Assert.That(File.ReadAllText(file), Is.EqualTo(Stetic), "without icons the file is as it was");
			Assert.That(File.ReadAllText(code), Does.Not.Contain("IconFactory"));
		}

		[Test]
		public void UsedAndWrongNamesAreRefused()
		{
			ProjectIcons.Add(file, "used", "stock:gtk-add Menu").Write();
			Assert.That(() => ProjectIcons.Delete(file, "used"), Throws.TypeOf<EditException>().With.Message.Contains("App.View"));
			Assert.That(() => ProjectIcons.Rename(file, "used", "other"), Throws.TypeOf<EditException>());
			Assert.That(() => ProjectIcons.Add(file, "used", "stock:gtk-add Menu"), Throws.TypeOf<EditException>());
			Assert.That(() => ProjectIcons.Add(file, "gtk-mine", "stock:gtk-add Menu"), Throws.TypeOf<EditException>());
			Assert.That(() => ProjectIcons.Add(file, "two words", "stock:gtk-add Menu"), Throws.TypeOf<EditException>());
		}

		[Test, RequiresThread(System.Threading.ApartmentState.STA)]
		public void RowsOfTheWindowFollowTheChanges()
		{
			// The window shuts down the dispatcher of its thread, so the thread is not shared with other tests
			using(var model = new App.DesignerModel(new RenderClient(Paths.Renderer), (path, solution) => SteticProject.Open(path, solution).Catalog)) {
				System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
				WindowPicture.Wait(model.OpenAsync(file));
				var window = new App.ProjectIconsWindow(model);
				var questions = new System.Collections.Generic.List<string>();
				window.Confirm = text => {
					questions.Add(text);
					return true;
				};
				string[] Names() => window.List.Items.Cast<App.ProjectIconsWindow.Row>().Select(r => r.Name).ToArray();
				WindowPicture.Wait(window.AddAsync("", "resource:App.icons.order.png"));
				WindowPicture.Wait(window.AddAsync("", "stock:gtk-add Menu"));
				Assert.That(Names(), Is.EqualTo(new[] { "order", "add" }), window.Message.Text);
				WindowPicture.Wait(window.RenameAsync("add", "plus"));
				WindowPicture.Wait(window.DeleteAsync("order"));
				Assert.That(Names(), Is.EqualTo(new[] { "plus" }), window.Message.Text);
				Assert.That(questions.Count, Is.EqualTo(2));
			}
		}

		[Test]
		public async System.Threading.Tasks.Task WindowChangesTheOpenedProject()
		{
			using(var model = new App.DesignerModel(new RenderClient(Paths.Renderer), (path, solution) => SteticProject.Open(path, solution).Catalog)) {
				await model.OpenAsync(file);
				await model.ChangeIconsAsync(ProjectIcons.Add(model.SteticFile, "order", "stock:gtk-add Menu"));
				Assert.That(model.ProjectIconList.Single().Name, Is.EqualTo("order"), model.Error);
				Assert.That(model.IconUsers("used"), Is.EqualTo(new[] { "App.View" }));
			}
		}
	}
}

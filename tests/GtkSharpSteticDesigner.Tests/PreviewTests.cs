using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class PreviewTests
	{
		private static string Child(string type, string id, string content = "") => "        <child>\n          <widget class=\"" + type + "\" id=\"" + id + "\"><property name=\"MemberName\" />" + content + "</widget>\n        </child>\n";

		private static readonly string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <widget class=\"Gtk.Dialog\" id=\"App.View\" design-size=\"420 360\">\n    <property name=\"MemberName\" />\n"
			+ "    <property name=\"Title\">Order</property>\n    <property name=\"Buttons\">0</property>\n    <child internal-child=\"VBox\">\n      <widget class=\"Gtk.VBox\" id=\"box\"><property name=\"MemberName\" />\n"
			+ Child("Gtk.Entry", "entry") + Child("Gtk.Label", "label1", "<property name=\"LabelProp\">label1</property>") + Child("Gtk.ComboBox", "combo") + Child("Gtk.CheckButton", "check", "<property name=\"Label\">Paid</property>")
			+ Child("Gtk.ScrolledWindow", "scroll", "<child><widget class=\"Gtk.TreeView\" id=\"table\"><property name=\"MemberName\" /></widget></child>")
			+ Child("Gtk.Button", "hidden", "<property name=\"Label\">Hidden</property><property name=\"Visible\">False</property>")
			+ "      </widget>\n    </child>\n    <child internal-child=\"ActionArea\">\n      <widget class=\"Gtk.HButtonBox\" id=\"actions\"><property name=\"MemberName\" /></widget>\n    </child>\n  </widget>\n</stetic-interface>\n";

		private TempProject temp;
		private App.DesignerModel model;
		private RenderClient renderer;

		[SetUp]
		public async Task SetUp()
		{
			temp = new TempProject();
			File.WriteAllText(temp.File("gui.stetic"), Stetic, new UTF8Encoding(false));
			renderer = new RenderClient(Paths.Renderer);
			model = new App.DesignerModel(new RenderClient(Paths.Renderer), (path, solution) => SteticProject.Open(path, solution).Catalog);
			await model.OpenAsync(temp.File("gui.stetic"));
			await model.ShowAsync("App.View");
		}

		[TearDown]
		public void TearDown()
		{
			model.Dispose();
			renderer.Dispose();
			temp.Dispose();
		}

		private RenderResult Picture(string set)
		{
			var request = model.PreviewRequest(set);
			request.PreviewPicture = true;
			var result = renderer.Render(request);
			Assert.That(result.Error, Is.Empty);
			var folder = System.Environment.GetEnvironmentVariable("PREVIEW_PICTURES");
			if(folder != null)
				File.WriteAllBytes(Path.Combine(folder, "preview " + set + ".png"), result.Png);
			return result;
		}

		[Test]
		public void TableKeepsItsPlaceWithMoreDataThanFits()
		{
			var table = model.Picture.Elements.Single(e => e.Id == "scroll");
			foreach(var set in PreviewSets.All) {
				var result = Picture(set);
				Assert.That(new[] { result.Width, result.Height }, Is.EqualTo(new[] { 420, 360 }), set);
				var shown = result.Elements.Single(e => e.Id == "scroll");
				Assert.That(new[] { shown.X, shown.Width }, Is.EqualTo(new[] { table.X, table.Width }), set);
				Assert.That(result.Elements.Any(e => e.Id == "hidden"), Is.EqualTo(set == PreviewSets.Everything), set);
			}
			Assert.That(Picture(PreviewSets.Usual).Png, Is.Not.EqualTo(Picture(PreviewSets.Empty).Png));
		}

		[Test]
		public async Task WindowLivesUntilTheDesignerCloses()
		{
			// Far to the left of the screen, so that nothing appears while the tests run
			await model.PreviewAsync(PreviewSets.Usual, -20000);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.IsPreviewShown, Is.True);
			await model.PreviewAsync(PreviewSets.LongTexts, -20000);
			Assert.That(model.IsPreviewShown, Is.True);
		}
	}
}

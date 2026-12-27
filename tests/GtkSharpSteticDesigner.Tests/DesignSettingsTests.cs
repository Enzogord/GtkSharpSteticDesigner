using System.IO;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class DesignSettingsTests
	{
		private const string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n"
			+ "  <widget class=\"Gtk.Window\" id=\"App.View\" design-size=\"300 200\">\n    <property name=\"MemberName\" />\n    <property name=\"Title\" translatable=\"yes\">Hello</property>\n"
			+ "    <child>\n      <widget class=\"Gtk.Image\" id=\"image1\">\n        <property name=\"MemberName\" />\n        <property name=\"Pixbuf\">resource:a.png</property>\n      </widget>\n    </child>\n  </widget>\n</stetic-interface>\n";

		// The same expressions as the original gives for these settings
		[TestCase("", "global::Mono.Unix.Catalog.GetString(\"Hello\")", "global::Gdk.Pixbuf.LoadFromResource(\"a.png\")")]
		[TestCase("<GtkDesignInfo />", "global::Mono.Unix.Catalog.GetString(\"Hello\")", "global::Gdk.Pixbuf.LoadFromResource(\"a.png\")")]
		[TestCase("<GtkDesignInfo generateGettext=\"False\" />", "Title = \"Hello\";", "global::Gdk.Pixbuf.LoadFromResource(\"a.png\")")]
		[TestCase("<GtkDesignInfo gettextClass=\"My.Text\" imageResourceLoaderClass=\"My.Pictures\" />", "global::My.Text.GetString(\"Hello\")", "global::My.Pictures.LoadFromResource(\"a.png\")")]
		public void CodeFollowsTheSettingsOfTheProject(string info, string text, string picture)
		{
			using(var temp = new TempProject()) {
				string file = temp.File("gui.stetic");
				File.WriteAllText(file, Stetic, new UTF8Encoding(false));
				File.WriteAllText(Path.Combine(temp.Root, "App.csproj"), "<Project><ProjectExtensions><MonoDevelop><Properties>" + info + "</Properties></MonoDevelop></ProjectExtensions></Project>");
				using(var project = SteticProject.Open(file)) {
					string code = project.Check(project.Document.Views[0]).Code;
					Assert.That(code, Does.Contain(text).And.Contain(picture));
				}
			}
		}

		[Test]
		public void WrongClassNameIsReported()
		{
			using(var temp = new TempProject()) {
				File.WriteAllText(Path.Combine(temp.Root, "App.csproj"), "<Project><GtkDesignInfo gettextClass=\"My Text\" /></Project>");
				Assert.That(() => DesignSettings.Read(temp.File("gui.stetic")), Throws.TypeOf<InvalidDataException>());
			}
		}
	}
}

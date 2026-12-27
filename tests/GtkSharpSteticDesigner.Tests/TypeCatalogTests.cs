using System.IO;
using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class TypeCatalogTests
	{
		private readonly TypeCatalog snapshot = Fixture.Get("Sample").NewCatalog();

		[Test]
		public void CategorySurvivesSnapshot()
		{
			const string text = "T|A.B||0|1||Sample controls\nT|A.C||0|1|\n";
			var catalog = new SnapshotTypeCatalog(new StringReader(text));
			Assert.That(catalog.Find("A.B").Category, Is.EqualTo("Sample controls"));
			Assert.That(catalog.Find("A.C").Category, Is.Null);
			var writer = new StringWriter();
			catalog.WriteSnapshot(writer);
			Assert.That(writer.ToString(), Is.EqualTo(text));
		}

		[Test]
		public void InheritedMembersAreFound()
		{
			Assert.That(snapshot.Is("Sample.Widgets.xButton", "Gtk.Button"));
			Assert.That(snapshot.GtkBase("Sample.Widgets.xTable"), Is.EqualTo("Gtk.Table"));
			Assert.That(snapshot.FindProperty("Sample.Widgets.xButton", "Sensitive").Type, Is.EqualTo("System.Boolean"));
			Assert.That(snapshot.FindEvent("Sample.Widgets.xButton", "Clicked"), Is.EqualTo("System.EventHandler"));
			Assert.That(snapshot.FindPackingType("Gtk.VBox"), Is.EqualTo("Gtk.Box+BoxChild"));
			Assert.That(snapshot.Find("No.Such"), Is.Null);
		}

		[Test]
		public void SnapshotSurvivesRoundTrip()
		{
			foreach(var line in Fixture.Get("Sample").Text("types.txt").Split('\n').Where(l => l.StartsWith("T|")))
				snapshot.Find(line.Split('|')[1]);
			var writer = new StringWriter();
			snapshot.WriteSnapshot(writer);
			Assert.That(writer.ToString() == Fixture.Get("Sample").Text("types.txt"));
		}

		/// <summary>The snapshot and the installed GTK# 2.12.45 must describe the same controls.</summary>
		[Test]
		public void InstalledGtkMatchesSnapshot()
		{
			using(var project = new TempProject()) {
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface />");
				SteticProject opened;
				try {
					opened = SteticProject.Open(project.Root);
				} catch(DirectoryNotFoundException ex) {
					Assert.Ignore(ex.Message);
					return;
				}
				using(opened) {
					var names = Fixture.Get("Sample").Text("types.txt").Split('\n').Where(l => l.StartsWith("T|Gtk.")).Select(l => l.Split('|')[1]).ToList();
					Assert.That(names.Count, Is.GreaterThan(30));
					var own = Fixture.Get("Sample").NewCatalog();
					foreach(var name in names) {
						Assert.That(opened.Catalog.Find(name), Is.Not.Null, name);
						own.Find(name);
					}
					var expected = new StringWriter();
					var actual = new StringWriter();
					own.WriteSnapshot(expected);
					opened.Catalog.WriteSnapshot(actual);
					Assert.That(actual.ToString(), Is.EqualTo(expected.ToString()));
				}
			}
		}
	}
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class SteticDocumentTests
	{
		private const string Small = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- <widget> -->\n<stetic-interface>\n  <widget class=\"Gtk.Bin\" id=\"A\">\n    <property name=\"Visible\">False</property>\n  </widget>\n"
			+ "  <widget class=\"Gtk.Bin\" id=\"B\" note=\"a>b\" />\n  <widget class=\"Gtk.Bin\" id='C'  >\n    <property name=\"X\" />\n  </widget >\n</stetic-interface>";

		[TestCase("Sample")]
		[TestCase("Sample.Views")]
		public void UnchangedFileIsSavedByteForByte(string name) =>
			Assert.That(Fixture.Get(name).NewDocument().ToBytes().SequenceEqual(Fixture.Get(name).Files["gui.stetic"]));

		[Test]
		public void EditingOneViewKeepsTheRestOfRealFile()
		{
			var document = Fixture.Get("Sample").NewDocument();
			string before = Fixture.Get("Sample").Text("gui.stetic");
			var view = document.FindView("Sample.OrderDialog");
			view.Element["property"].InnerText = "CHANGED";
			string after = Encoding.UTF8.GetString(document.ToBytes());

			var a = before.Split('\n');
			var b = after.Split('\n');
			Assert.That(b.Length, Is.EqualTo(a.Length));
			Assert.That(Enumerable.Range(0, a.Length).Count(i => a[i] != b[i]), Is.EqualTo(1));
			Assert.That(document.Views.Count(v => v.IsModified), Is.EqualTo(1));
		}

		[TestCase("\n", false)]
		[TestCase("\r\n", false)]
		[TestCase("\r\n", true)]
		public void EditKeepsLineEndingsAndBom(string newLine, bool bom)
		{
			string text = Small.Replace("\n", newLine);
			var bytes = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
			var document = SteticDocument.Parse(bytes);
			document.FindView("A").Element["property"].InnerText = "True";
			var expected = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(text.Replace("False", "True"))).ToArray();
			Assert.That(document.ToBytes(), Is.EqualTo(expected));
		}

		[TestCase("A")]
		[TestCase("B")]
		[TestCase("C")]
		public void OnlyTheEditedViewIsRewritten(string id)
		{
			var document = SteticDocument.Parse(Small);
			document.FindView(id).Element.SetAttribute("id", "Z");
			var again = SteticDocument.Parse(document.ToBytes());
			Assert.That(again.Views.Select(v => v.Id), Is.EqualTo(new[] { "A", "B", "C" }.Select(v => v == id ? "Z" : v)));
			Assert.That(again.Views.Count(v => SteticDocument.Parse(Small).Views.Any(o => o.Element.OuterXml == v.Element.OuterXml)), Is.EqualTo(2));
		}

		[Test]
		public void RepeatedSavesUseFreshPositions()
		{
			using(var project = new TempProject()) {
				string path = project.File("gui.stetic");
				var document = SteticDocument.Parse(Small);
				document.FindView("A").Element["property"].InnerText = "a long new value";
				document.Save(path);
				Assert.That(document.IsModified, Is.False);
				document.FindView("C").Element["property"].InnerText = "more";
				document.Save(path);
				string text = File.ReadAllText(path);
				Assert.That(text, Does.Contain("a long new value").And.Contain("more").And.Contain("id=\"B\" note=\"a>b\" />"));
				Assert.That(SteticDocument.Load(path).Views.Count, Is.EqualTo(3));
				Assert.That(Directory.GetFiles(project.GtkGui).Length, Is.EqualTo(1), "no temporary files must be left");
			}
		}

		[Test]
		public void ForeignXmlIsRejected() => Assert.Throws<InvalidDataException>(() => SteticDocument.Parse("<project />"));
	}
}

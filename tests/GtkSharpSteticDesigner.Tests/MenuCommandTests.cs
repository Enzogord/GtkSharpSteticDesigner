using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class MenuCommandTests
	{
		private SteticDocument document;
		private ViewEditor editor;

		private const string View = "Sample.Views.FilterListView";

		[SetUp]
		public void SetUp()
		{
			document = Fixture.Sample.NewDocument();
			var catalog = Fixture.Sample.NewCatalog();
			editor = new ViewEditor(document, document.FindView(View), catalog, new Conventions(document, catalog));
		}

		private string Root => Markup.Widgets(document.FindView(View).Element).First(w => w.Class().EndsWith("VBox")).Id();

		[Test]
		public void OptionsOfABoxAreToggled()
		{
			string entry = editor.Add("Gtk.Entry", Root, Place.Inside);
			Assert.That(editor.Option(entry, "XExpand"), Is.Null, "the element is not in a table");
			bool fill = editor.Option(entry, "Fill").Value;
			editor.ToggleOption(entry, "Fill");
			Assert.That(editor.Option(entry, "Fill"), Is.EqualTo(!fill));
			Assert.That(((System.Xml.XmlElement)editor.Find(entry).ParentNode)["packing"].Value("AutoSize"), Is.EqualTo("False"));
			editor.Undo();
			Assert.That(editor.Option(entry, "Fill"), Is.EqualTo(fill), "one step is undone at once");
		}

		[Test]
		public void PageIsDeletedWithItsContentsInOneStep()
		{
			string book = editor.Add("Gtk.Notebook", Root, Place.Inside);
			string page = editor.Add("Gtk.Entry", book + "/0");
			editor.InsertEmpty(page, true);
			string before = document.FindView(View).Element.OuterXml;
			editor.DeletePage(book, 0);
			Assert.That(EmptySlot.Children(editor.Find(book)).Count, Is.EqualTo(1));
			Assert.That(editor.Find(book).Elements("child").Count(), Is.EqualTo(2), "the page and its title");
			editor.Undo();
			Assert.That(document.FindView(View).Element.OuterXml, Is.EqualTo(before));
		}

		[Test]
		public void BorderAndButtons()
		{
			editor.ChangeBorderWidth(Root, 3);
			editor.ChangeBorderWidth(Root, 3);
			Assert.That(editor.Find(Root).Value("BorderWidth"), Is.EqualTo("6"));
			editor.ChangeBorderWidth(Root, -30);
			Assert.That(editor.Find(Root).Value("BorderWidth") ?? "0", Is.EqualTo("0"));
			Assert.That(() => editor.ChangeBorderWidth(editor.Add("Gtk.Entry", Root, Place.Inside), 3), Throws.TypeOf<EditException>());

			string box = editor.Add("Gtk.HButtonBox", Root, Place.Inside);
			string first = editor.InsertButton(box, null, true), second = editor.InsertButton(box, first, false);
			Assert.That(EmptySlot.Children(editor.Find(box)).Select(c => c["widget"]?.Id()).Where(i => i != null), Is.EqualTo(new[] { second, first }));
		}
	}
}

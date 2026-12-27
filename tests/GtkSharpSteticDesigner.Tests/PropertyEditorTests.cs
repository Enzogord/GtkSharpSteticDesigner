using System.Linq;
using System.Windows.Input;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class PropertyEditorTests
	{
		private const string View = "Sample.Views.FilterListView";

		[Test]
		public void TextFlagsAndTheTextSwitchOfAComboBox()
		{
			var document = Fixture.Sample.NewDocument();
			var catalog = Fixture.Sample.NewCatalog();
			var conventions = new Conventions(document, catalog);
			var editor = new ViewEditor(document, document.FindView(View), catalog, conventions);
			var box = Markup.Widgets(document.FindView(View).Element).First(w => w.Class().EndsWith("VBox")).Id();
			PropertyEntry Entry(string id, string name) => PropertyList.Describe(editor.Find(id), false, catalog, conventions).FirstOrDefault(p => p.Group == PropertyGroup.Property && p.Name == name);

			string label = editor.Add("Gtk.Label", box, Place.Inside);
			Assert.That(Entry(label, "LabelProp").IsTranslated, Is.True);
			editor.SetTranslated(label, "LabelProp", false);
			Assert.That(Entry(label, "LabelProp").IsTranslated, Is.False);
			editor.SetProperty(label, "LabelProp", "Other");
			Assert.That(Entry(label, "LabelProp").IsTranslated, Is.False, "a new text keeps the choice");
			Assert.That(() => editor.SetTranslated(label, "Tooltip", true), Throws.TypeOf<EditException>());

			Assert.That(Entry(label, "Events").Kind, Is.EqualTo(PropertyKind.Flags));
			Assert.That(PropertyList.FindProblem(Entry(label, "Events"), "ExposureMask, ButtonPressMask"), Is.Null);

			string combo = editor.Add("Gtk.ComboBox", box, Place.Inside);
			editor.SetProperty(combo, "IsTextCombo", "False");
			Assert.That(Entry(combo, "IsTextCombo").Value, Is.EqualTo("False"));
			editor.SetProperty(combo, "IsTextCombo", "True");
			Assert.That(Entry(combo, "IsTextCombo").Value, Is.EqualTo("True"));
			Assert.That(Entry(combo, "Items"), Is.Not.Null);
		}

		[TestCase(Key.S, ModifierKeys.Control, "<Primary>s")]
		[TestCase(Key.F5, ModifierKeys.None, "F5")]
		[TestCase(Key.D1, ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Control, "<Primary><Shift><Alt>1")]
		[TestCase(Key.LeftCtrl, ModifierKeys.Control, null)]
		public void PressedKeysAreNamedAsGtkNamesThem(Key key, ModifierKeys modifiers, string expected) =>
			Assert.That(Accelerator.Name(key, modifiers), Is.EqualTo(expected));
	}
}

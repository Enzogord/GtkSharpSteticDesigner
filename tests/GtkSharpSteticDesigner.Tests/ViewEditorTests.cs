using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Edits of small markup: each one is checked by its result, by undo and by redo.</summary>
	public class ViewEditorTests
	{
		private static readonly TypeCatalog catalog = Fixture.Sample.NewCatalog();
		private static readonly Conventions conventions = new Conventions(Fixture.Sample.NewDocument(), catalog);

		private const string Source = @"<stetic-interface>
  <widget class=""Gtk.Bin"" id=""My.View"" design-size=""300 200"">
    <property name=""MemberName"" />
    <child>
      <widget class=""Gtk.VBox"" id=""box"">
        <property name=""MemberName"" />
        <child>
          <widget class=""Sample.Widgets.xButton"" id=""a"">
            <property name=""MemberName"" />
            <property name=""CanFocus"">True</property>
            <property name=""Type"">TextOnly</property>
            <property name=""Label"" translatable=""yes"">A</property>
            <property name=""UseUnderline"">True</property>
          </widget>
          <packing>
            <property name=""Position"">0</property>
            <property name=""AutoSize"">True</property>
            <property name=""Expand"">False</property>
            <property name=""Fill"">False</property>
          </packing>
        </child>
        <child>
          <widget class=""Gtk.Label"" id=""b"">
            <property name=""MemberName"" />
            <property name=""LabelProp"" translatable=""yes"">B</property>
            <property name=""MnemonicWidget"">a</property>
          </widget>
          <packing>
            <property name=""Position"">1</property>
            <property name=""AutoSize"">True</property>
          </packing>
        </child>
        <child>
          <widget class=""Gtk.Table"" id=""table"">
            <property name=""MemberName"" />
            <property name=""NRows"">2</property>
            <property name=""NColumns"">2</property>
            <child>
              <placeholder />
            </child>
            <child>
              <widget class=""Gtk.Entry"" id=""cell"">
                <property name=""MemberName"" />
              </widget>
              <packing>
                <property name=""TopAttach"">1</property>
                <property name=""BottomAttach"">2</property>
                <property name=""AutoSize"">True</property>
                <property name=""XOptions"">Fill</property>
                <property name=""XExpand"">False</property>
                <property name=""XFill"">True</property>
                <property name=""XShrink"">False</property>
              </packing>
            </child>
          </widget>
          <packing>
            <property name=""Position"">2</property>
            <property name=""AutoSize"">True</property>
          </packing>
        </child>
        <child>
          <widget class=""Gtk.Notebook"" id=""tabs"">
            <property name=""MemberName"" />
            <child>
              <widget class=""Gtk.VBox"" id=""page1"">
                <property name=""MemberName"" />
              </widget>
            </child>
            <child>
              <widget class=""Gtk.Label"" id=""title1"">
                <property name=""MemberName"" />
              </widget>
              <packing>
                <property name=""type"">tab</property>
              </packing>
            </child>
          </widget>
          <packing>
            <property name=""Position"">3</property>
            <property name=""AutoSize"">True</property>
          </packing>
        </child>
      </widget>
    </child>
  </widget>
  <widget class=""Gtk.Bin"" id=""My.Outer"">
    <property name=""MemberName"" />
    <child>
      <widget class=""My.View"" id=""inner"" />
    </child>
  </widget>
</stetic-interface>";

		private SteticDocument document;
		private SteticView view;
		private ViewEditor editor;

		[SetUp]
		public void SetUp()
		{
			document = SteticDocument.Parse(Source.Replace("\r\n", "\n"));
			view = document.Views[0];
			editor = new ViewEditor(document, view, catalog, conventions);
		}

		/// <summary>Every successful edit test ends with undoing back to the source text and redoing.</summary>
		[TearDown]
		public void UndoRestoresSource()
		{
			string changed = view.Element.OuterXml;
			AssertIndented(view.Element, 1);
			int steps = 0;
			for(; editor.CanUndo; steps++)
				editor.Undo();
			Assert.That(System.Text.Encoding.UTF8.GetString(document.ToBytes()), Is.EqualTo(Source.Replace("\r\n", "\n")));
			for(; steps > 0; steps--)
				editor.Redo();
			Assert.That(view.Element.OuterXml, Is.EqualTo(changed));
			Assert.That(editor.CanRedo, Is.False);
		}

		private static void AssertIndented(XmlElement element, int depth)
		{
			foreach(var child in element.ChildNodes.OfType<XmlElement>()) {
				Assert.That(child.PreviousSibling?.Value, Is.EqualTo("\n" + new string(' ', (depth + 1) * 2)), "indentation before " + child.OuterXml.Split('\n')[0]);
				AssertIndented(child, depth + 1);
			}
			if(element.ChildNodes.OfType<XmlElement>().Any())
				Assert.That(element.LastChild.Value, Is.EqualTo("\n" + new string(' ', depth * 2)));
		}

		private string Children(string id) => string.Join(" ", editor.Find(id).Elements("child").Select(c => c["widget"]?.Id() ?? "_"));
		private string Pack(string id, string name) => ((XmlElement)editor.Find(id).ParentNode)["packing"]?.Value(name);
		private string Names(string id) => string.Join(" ", editor.Find(id).Elements("property").Select(p => p.GetAttribute("name")));

		[TestCase("Gtk.Button"), TestCase("Gtk.ToggleButton")]
		public void ButtonTakesContentsInsteadOfText(string type)
		{
			string id = editor.Add(type, "a", Place.After);
			Assert.That(editor.Accepts(editor.Find(id)), Is.False);
			editor.SetProperty(id, "Type", "Custom");
			Assert.That(Names(id), Is.EqualTo("MemberName CanFocus Type"));
			Assert.That(EmptySlot.Of(editor.Find(id)).Single().Id, Is.EqualTo(id + "/0"));
			string box = editor.Add("Gtk.HBox", id + "/0"), image = editor.Add("Gtk.Image", box + "/0");
			Assert.That(Children(id), Is.EqualTo(box));
			Assert.That(editor.Accepts(editor.Find(id)), Is.False);
			Assert.That(ViewCodeGenerator.Generate(view.Element, catalog).Code, Does.Contain($"this.{id}.Add(this.{box});"));
			editor.Delete(box);
			Assert.That(Children(id), Is.EqualTo("_"));
			editor.Add("Gtk.Entry", id + "/0");
			editor.SetProperty(id, "Type", "TextOnly");
			Assert.That(Children(id), Is.Empty);
			Assert.That(editor.Find(id).Value("Label"), Is.EqualTo(id));
		}

		[TestCase("Gtk.CheckButton"), TestCase("Gtk.RadioButton")]
		public void CheckButtonTakesContentsInsteadOfLabel(string type)
		{
			string id = editor.Add(type, "a", Place.After);
			editor.SetProperty(id, "Label", "Text");
			editor.SetProperty(id, "HasLabel", "False");
			Assert.That(Children(id), Is.EqualTo("_"));
			Assert.That(Pack(id, "Expand"), Is.Not.EqualTo("False"), "an empty place stretches");
			string image = editor.Add("Gtk.Image", id + "/0");
			Assert.That(Children(id), Is.EqualTo(image));
			Assert.That(Pack(id, "Expand"), Is.EqualTo("False"));
			Assert.That(ViewCodeGenerator.Generate(view.Element, catalog).Code, Does.Contain($"this.{id}.Remove(this.{id}.Child);"));
			editor.SetProperty(id, "HasLabel", "True");
			Assert.That(Children(id), Is.Empty);
			Assert.That(editor.Find(id).Value("Label"), Is.EqualTo("Text"));
		}

		private void Fails(TestDelegate edit, string part)
		{
			string before = view.Element.OuterXml;
			bool undo = editor.CanUndo;
			Assert.That(Assert.Throws<EditException>(edit).Message, Does.Contain(part));
			Assert.That(view.Element.OuterXml, Is.EqualTo(before));
			Assert.That(editor.CanUndo, Is.EqualTo(undo));
		}

		[Test]
		public void PropertyIsChangedAddedInPlaceAndReset()
		{
			editor.SetProperty("a", "Label", "New");
			editor.SetProperty("a", "Sensitive", "False");
			Assert.That(Names("a"), Is.EqualTo("MemberName Sensitive CanFocus Type Label UseUnderline"));
			Assert.That(editor.Find("a").Property("Label").OuterXml, Is.EqualTo("<property name=\"Label\" translatable=\"yes\">New</property>"));
			editor.ResetProperty("a", "Sensitive");
			Assert.That(Names("a"), Does.Not.Contain("Sensitive"));
		}

		[Test]
		public void SameValueIsNotAnEdit()
		{
			editor.SetProperty("a", "Label", "A");
			Assert.That(editor.CanUndo, Is.False);
		}

		[Test]
		public void SpecialCharactersSurvive()
		{
			editor.SetProperty("b", "LabelProp", "<b>1 & 2</b>\n\"end\"");
			Assert.That(SteticDocument.Parse(document.ToBytes()).Views[0].Element.SelectSingleNode("//widget[@id='b']/property[@name='LabelProp']").InnerText, Is.EqualTo("<b>1 & 2</b>\n\"end\""));
		}

		[Test]
		public void WrongValueIsRejected()
		{
			Fails(() => editor.SetProperty("cell", "MaxLength", "many"), "MaxLength");
			Fails(() => editor.SetProperty("b", "Justify", "Sideways"), "Justify");
			Fails(() => editor.SetProperty("b", "MnemonicWidget", "nobody"), "nobody");
			Fails(() => editor.Resize(0, null), "from 1 to");
			Fails(() => editor.Resize(null, 8001), "from 1 to");
			editor.Resize(640, null);
			Assert.That(view.Element.GetAttribute("design-size"), Is.EqualTo("640 200"));
			editor.Resize(null, 480);
			Assert.That(view.Element.GetAttribute("design-size"), Is.EqualTo("640 480"));
		}

		[Test]
		public void ButtonKindKeepsPropertiesConsistent()
		{
			editor.SetProperty("a", "Icon", "stock:gtk-add Menu");
			Assert.That(editor.Find("a").Value("Type"), Is.EqualTo("TextAndIcon"));
			editor.SetProperty("a", "Type", "StockItem");
			Assert.That(Names("a"), Does.Contain("UseStock").And.Contain("StockId").And.Not.Contain("Label").And.Not.Contain("Icon"));
			editor.SetProperty("a", "Type", "TextOnly");
			Assert.That(Names("a"), Does.Not.Contain("Stock"));
			Assert.That(editor.Find("a").Value("Label"), Is.EqualTo("a"));
		}

		[Test]
		public void SignalIsAddedChangedAndRemoved()
		{
			editor.SetSignal("a", "Clicked", "OnA");
			Assert.That(ViewCodeGenerator.Generate(view.Element, catalog).Code, Does.Contain("this.a.Clicked += new global::System.EventHandler(this.OnA);"));
			editor.SetSignal("a", "Clicked", "OnB");
			editor.SetSignal("table", "Added", "OnAdded");
			Assert.That(editor.Find("table").ChildNodes.OfType<XmlElement>().Select(e => e.LocalName), Is.EqualTo(new[] { "property", "property", "property", "signal", "child", "child" }));
			editor.SetSignal("a", "Clicked", "");
			Assert.That(editor.Find("a")["signal"], Is.Null);
			Fails(() => editor.SetSignal("a", "NoEvent", "On"), "NoEvent");
			Fails(() => editor.SetSignal("a", "Clicked", "two words"), "two words");
		}

		[Test]
		public void RenameUpdatesReferences()
		{
			// C# allows letters of any alphabet in names
			editor.Rename("a", "\u0438\u043C\u044F");
			Assert.That(editor.Find("b").Value("MnemonicWidget"), Is.EqualTo("\u0438\u043C\u044F"));
			Fails(() => editor.Rename("\u0438\u043C\u044F", "b"), "already taken");
			Fails(() => editor.Rename("b", "1b"), "1b");
			Fails(() => editor.Rename("My.View", "X"), "class");
		}

		[Test]
		public void AddInsideAndBeside()
		{
			Assert.That(editor.Add("Gtk.Entry", "box"), Is.EqualTo("entry1"));
			Assert.That(editor.Add("Sample.Widgets.xButton", "a"), Is.EqualTo("xbutton1"));
			Assert.That(editor.Add("Gtk.HBox", "a", Place.Before), Is.EqualTo("hbox1"));
			Assert.That(Children("box"), Is.EqualTo("hbox1 a xbutton1 b table tabs entry1"));
			Assert.That(editor.Find("box").Elements("child").Select(c => c["packing"].Value("Position")), Is.EqualTo(new[] { "0", "1", "2", "3", "4", "5", "6" }));
			Assert.That(Names("xbutton1"), Is.EqualTo("MemberName CanFocus Type Label UseUnderline"));
			Assert.That(new[] { Pack("xbutton1", "Expand"), Pack("xbutton1", "Fill") }, Is.EqualTo(new[] { "False", "False" }));
		}

		[Test]
		public void AddToTableTakesFreeCellsThenGrows()
		{
			string first = editor.Add("Gtk.Label", "table");
			Assert.That(Children("table"), Is.EqualTo("_ _ cell " + first), "two free cells are left, one placeholder for each");
			Assert.That(new[] { Pack(first, "TopAttach"), Pack(first, "LeftAttach") }, Is.EqualTo(new string[] { null, null }));
			editor.Add("Gtk.Label", "table");
			editor.Add("Gtk.Label", "table");
			string fifth = editor.Add("Gtk.Label", "cell");
			Assert.That(editor.Find("table").Value("NRows"), Is.EqualTo("3"));
			Assert.That(new[] { Pack(fifth, "TopAttach"), Pack(fifth, "BottomAttach") }, Is.EqualTo(new[] { "2", "3" }));
		}

		private string Empty(string id) => string.Join(" ", EmptySlot.Of(editor.Find(id)).Select(s => s.Id));

		[Test]
		public void EmptyCellsAreFilledByName()
		{
			Assert.That(Empty("table"), Is.EqualTo("table/0,0 table/0,1 table/1,1"));
			string id = editor.Add("Gtk.Label", "table/1,1");
			Assert.That(new[] { Pack(id, "TopAttach"), Pack(id, "LeftAttach") }, Is.EqualTo(new[] { "1", "1" }));
			Assert.That(Empty("table"), Is.EqualTo("table/0,0 table/0,1"));
			editor.Move("a", "table/0,1");
			Assert.That(new[] { Pack("a", "TopAttach"), Pack("a", "LeftAttach") }, Is.EqualTo(new[] { null, "1" }));
			editor.Move(id, "table/0,0");
			Assert.That(Empty("table"), Is.EqualTo("table/1,1"));
			editor.Delete("cell");
			Assert.That(Children("table").Count(c => c == '_'), Is.EqualTo(2), "as many placeholders as free cells");
			Fails(() => editor.Add("Gtk.Label", "table/0,0"), "already taken");
			Fails(() => editor.Delete("table/1,1"), "together with its row");
		}

		[Test]
		public void WideElementKeepsSizeOnlyWhereItFits()
		{
			editor.SetPacking("cell", "RightAttach", "2");
			editor.Move("cell", "table/0,0");
			Assert.That(new[] { Pack("cell", "TopAttach"), Pack("cell", "RightAttach") }, Is.EqualTo(new[] { null, "2" }));
			editor.Move("cell", "table/1,1");
			Assert.That(new[] { Pack("cell", "LeftAttach"), Pack("cell", "RightAttach") }, Is.EqualTo(new[] { "1", "2" }));
		}

		[Test]
		public void NewBoxHasEmptyPlaces()
		{
			string box = editor.Add("Gtk.HBox", "a");
			Assert.That(Children(box), Is.EqualTo("_ _ _"));
			string last = editor.Add("Gtk.Entry", box + "/2");
			Assert.That(Children(box), Is.EqualTo("_ _ " + last));
			Assert.That(Pack(last, "Position"), Is.EqualTo("2"));
			string first = editor.Add("Gtk.Entry", box);
			Assert.That(Children(box), Is.EqualTo(first + " _ " + last));
			editor.Move(first, box + "/1");
			Assert.That(Children(box), Is.EqualTo("_ " + first + " " + last), "the element leaves an empty place");
			foreach(var id in new[] { box + "/0", first, box + "/0", last })
				editor.Delete(id);
			Assert.That(Children(box), Is.EqualTo("_"));
			editor.Delete(box + "/0");
			Assert.That(Children("box"), Does.Not.Contain(box), "without places the box is deleted too");
		}

		[Test]
		public void EmptyPlaceIsInsertedAndDeleted()
		{
			Assert.That(editor.InsertEmpty("b", false), Is.EqualTo("box/1"));
			Assert.That(Children("box"), Is.EqualTo("a _ b table tabs"));
			Assert.That(Pack("b", "Position"), Is.EqualTo("2"));
			Assert.That(editor.InsertEmpty("box/1", true), Is.EqualTo("box/2"));
			editor.Delete("box/1");
			editor.Delete("box/1");
			Assert.That(Children("box"), Is.EqualTo("a b table tabs"));
			Assert.That(Pack("b", "Position"), Is.EqualTo("1"));
			Assert.That(editor.InsertEmpty("page1/0", true), Is.EqualTo("page1/0"));
			Assert.That(Children("page1"), Is.EqualTo("_ _"));
			Fails(() => editor.InsertEmpty("cell", true), "only to a box");
		}

		[Test]
		public void PlacesOfOtherContainers()
		{
			editor.Add("Gtk.HPaned", "page1/0");
			Assert.That(Empty("hpaned1"), Is.EqualTo("hpaned1/0 hpaned1/1"));
			editor.Add("Gtk.Frame", "hpaned1/0");
			Assert.That(Children("frame1") + " | " + Empty("GtkAlignment"), Is.EqualTo("GtkAlignment GtkLabel | GtkAlignment/0"));
			editor.Add("Gtk.ScrolledWindow", "GtkAlignment/0");
			string label = editor.Add("Gtk.Label", "GtkViewport/0");
			Assert.That(Children("scrolledwindow1") + " " + Children("GtkViewport"), Is.EqualTo("GtkViewport " + label));
			Assert.That(Empty("scrolledwindow1") + Empty("frame1") + Empty("a"), Is.Empty);
			Fails(() => editor.Move("hpaned1", "frame1"), "inside itself");
			editor.Delete("frame1");
			Fails(() => editor.Delete("hpaned1/0"), "cannot be deleted");
		}

		[Test]
		public void TitleOfNewTabDoesNotTakeTheNameOfThePage()
		{
			void NamesAreDifferent() => Assert.That(Markup.Widgets(view.Element).Select(w => w.Id()), Is.Unique);
			string added = editor.Add("Gtk.Label", "tabs");
			NamesAreDifferent();
			Assert.That(Children("tabs"), Is.EqualTo("page1 title1 " + added + " label2"));
			string other = editor.Add("Gtk.Label", "box");
			editor.Move(other, "tabs");
			NamesAreDifferent();
			editor.InsertEmpty(added, true);
			editor.Add("Gtk.Label", "tabs/2");
			NamesAreDifferent();
		}

		[Test]
		public void AddToNotebookCreatesTab()
		{
			string id = editor.Add("Gtk.VBox", "tabs");
			Assert.That(Children("tabs"), Is.EqualTo("page1 title1 " + id + " label1"));
			Assert.That(Pack(id, "Position"), Is.EqualTo("1"));
			Assert.That(ViewCodeGenerator.Generate(view.Element, catalog).Code, Does.Contain("SetTabLabel(this." + id + ", this.label1)"));
			editor.MoveBy(id, -1);
			Assert.That(Children("tabs"), Is.EqualTo(id + " label1 page1 title1"));
			editor.Delete("page1");
			Assert.That(Children("tabs"), Is.EqualTo(id + " label1 _ title1"), "the page stays until its empty place is deleted");
			editor.Delete("tabs/1");
			Assert.That(Children("tabs"), Is.EqualTo(id + " label1"));
			string empty = editor.InsertEmpty(id, true);
			Assert.That(empty + ": " + Children("tabs"), Is.EqualTo("tabs/1: " + id + " label1 _ label2"));
			Assert.That(editor.Find("tabs").Value("CurrentPage"), Is.EqualTo("1"));
			Fails(() => editor.Delete("label1"), "together with its page");
		}

		[Test]
		public void TreeGetsScrollingAndBoxGetsViewport()
		{
			string tree = editor.Add("Sample.Widgets.xTreeView", "box");
			Assert.That(Children("GtkScrolledWindow"), Is.EqualTo(tree));
			string scroll = editor.Add("Gtk.ScrolledWindow", "box");
			string inner = editor.Add("Gtk.VBox", scroll);
			Assert.That(Children(scroll), Is.EqualTo("GtkViewport"));
			Assert.That(Children("GtkViewport"), Is.EqualTo(inner));
			editor.Delete(inner);
			Assert.That(Children(scroll) + " | " + Children("GtkViewport"), Is.EqualTo("GtkViewport | _"));
			editor.Delete("GtkViewport/0");
			editor.Delete(tree);
			Assert.That(view.Element.OuterXml, Does.Not.Contain("ScrolledWindow"));
		}

		[Test]
		public void StretchingContentsChangePackingAround()
		{
			string row = editor.Add("Gtk.HBox", "box");
			Assert.That(Pack(row, "Expand"), Is.Null, "empty places stretch");
			string entry = editor.Add("Gtk.Entry", row + "/0");
			Assert.That(Pack(entry, "Expand"), Is.Null);
			editor.Delete(row + "/2");
			editor.Delete(row + "/1");
			Assert.That(Pack(row, "Expand") + Pack(row, "Fill"), Is.EqualTo("FalseFalse"), "an entry stretches only along the row");
			editor.SetProperty(editor.Add("Gtk.TextView", row), "ShowScrollbars", "False");
			Assert.That(Children(row), Is.EqualTo("entry1 textview1"));
			editor.SetPacking("entry1", "Expand", "False");
			Assert.That(Pack("entry1", "AutoSize"), Is.EqualTo("False"), "the packing is chosen by hand now");
			Assert.That(Pack("b", "Expand"), Is.Null, "the packing that no edit touches stays");
		}

		[Test]
		public void LinkedProperties()
		{
			string first = editor.Add("Gtk.RadioButton", "box"), second = editor.Add("Gtk.RadioButton", "box");
			Assert.That(editor.Find(first).Value("Active") + editor.Find(second).Value("Active"), Is.EqualTo("True"));
			editor.SetProperty(second, "Group", "other");
			Assert.That(editor.Find(second).Value("Active"), Is.EqualTo("True"));

			editor.SetProperty(first, "Group", "other");
			editor.SetProperty(first, "Active", "True");
			Assert.That(editor.Find(second).Value("Active"), Is.Null, "only one button of a group is active");

			string buttons = editor.Add("Gtk.HButtonBox", "box");
			editor.SetProperty(buttons, "Size", "3");
			Assert.That(Children(buttons), Is.EqualTo("button1 button2 button3"));
			editor.SetProperty(buttons, "Size", "1");
			Assert.That(Children(buttons), Is.EqualTo("button1"));
			editor.SetProperty("button1", "HasDefault", "True");
			Assert.That(editor.Find("button1").Value("CanDefault"), Is.EqualTo("True"));

			string scale = editor.Add("Sample.Widgets.xSpinButton", "box");
			editor.SetProperty(scale, "Upper", "007.50");
			Assert.That(editor.Find(scale).Value("Upper"), Is.EqualTo("7.5"));
			editor.ResetProperty(scale, "Upper");
			Assert.That(editor.Find(scale).Value("Upper"), Is.EqualTo("100"));
			editor.SetProperty(scale, "Numeric", "False", true);
			Assert.That(editor.Find(scale).Value("Numeric"), Is.EqualTo("False"), "the value chosen by the user is not replaced by that of a new control");
		}

		[Test]
		public void ImpossiblePlacesAreRefused()
		{
			Fails(() => editor.Add("Gtk.Entry", "My.View", Place.Inside), "already has contents");
			Fails(() => editor.Add("Gtk.Entry", "a", Place.Inside), "does not accept");
			Fails(() => editor.Add("Gtk.Entry", "title1", Place.After), "no room");
			Fails(() => editor.Add("Gtk.Window", "box"), "cannot be placed");
			Fails(() => editor.Add("No.Such", "box"), "was not found");
			Fails(() => editor.Add("My.View", "box"), "in itself");
			Fails(() => editor.Add("My.Outer", "box"), "in itself");
			Fails(() => editor.Delete("My.View"), "The view itself");
		}

		[Test]
		public void MoveWithinAndBetweenContainers()
		{
			editor.Move("tabs", "a", Place.Before);
			Assert.That(Children("box"), Is.EqualTo("tabs a b table"));
			editor.Move("tabs", "b", Place.After);
			Assert.That(Children("box"), Is.EqualTo("a b tabs table"));
			editor.MoveBy("a", 100);
			Assert.That(Children("box"), Is.EqualTo("b tabs table a"));
			editor.Move("b", "page1");
			Assert.That(Children("box") + " | " + Children("page1"), Is.EqualTo("_ tabs table a | b"));
			Assert.That(Pack("tabs", "Position"), Is.EqualTo("1"));
			editor.Move("a", "table");
			Assert.That(Pack("a", "Expand"), Is.Null);
			Assert.That(Pack("a", "XOptions"), Is.EqualTo("Fill"));
			editor.Move("cell", "b", Place.After);
			Assert.That(Pack("cell", "TopAttach"), Is.Null);
			Assert.That(Pack("cell", "Position"), Is.EqualTo("1"));
			Fails(() => editor.Move("tabs", "page1"), "inside itself");
		}

		[Test]
		public void DeleteClearsReferencesAndPositions()
		{
			editor.Delete("a");
			Assert.That(Children("box"), Is.EqualTo("_ b table tabs"), "an empty place is left");
			editor.Delete("box/0");
			Assert.That(Children("box"), Is.EqualTo("b table tabs"));
			Assert.That(Pack("b", "Position"), Is.EqualTo("0"));
			Assert.That(editor.Find("b").Property("MnemonicWidget"), Is.Null);
			editor.Delete("box");
			Assert.That(view.Element["child"]["widget"], Is.Null);
			Fails(() => editor.Delete("My.View/0"), "at least one place");
			Assert.That(editor.Add("Gtk.VBox", "My.View"), Is.EqualTo("vbox1"));
		}

		[Test]
		public void PasteRenamesTakenNames()
		{
			string copy = editor.Copy("box");
			string pasted = editor.Paste(copy, "page1");
			Assert.That(pasted, Is.EqualTo("box1"));
			Assert.That(Children("box1"), Is.EqualTo("a1 b1 table1 tabs1"));
			Assert.That(editor.Find("b1").Value("MnemonicWidget"), Is.EqualTo("a1"));
			var ids = Markup.Widgets(view.Element).Select(w => w.Id()).ToList();
			Assert.That(ids, Is.Unique);
			Fails(() => editor.Paste("just text", "box"), "clipboard");
			Fails(() => editor.Paste("<a/>", "box"), "clipboard");
		}

		[Test]
		public void PackingOptionsStayConsistent()
		{
			editor.SetPacking("cell", "XOptions", "Expand, Fill");
			Assert.That(new[] { Pack("cell", "XExpand"), Pack("cell", "XFill"), Pack("cell", "XShrink"), Pack("cell", "AutoSize") }, Is.EqualTo(new[] { "True", "True", "False", "False" }));
			editor.SetPacking("cell", "RightAttach", "4");
			Assert.That(editor.Find("table").Value("NColumns"), Is.EqualTo("4"));
			Fails(() => editor.SetPacking("cell", "TopAttach", "5"), "greater than its start");
			editor.SetPacking("b", "Position", "0");
			Assert.That(Children("box"), Is.EqualTo("b a table tabs"));
			editor.SetPacking("b", "Expand", "False");
			Assert.That(Pack("b", "AutoSize"), Is.EqualTo("False"));
		}

		[Test]
		public void TableLines()
		{
			editor.InsertLine("table", false, 0);
			Assert.That(new[] { Pack("cell", "TopAttach"), Pack("cell", "BottomAttach"), editor.Find("table").Value("NRows") }, Is.EqualTo(new[] { "2", "3", "3" }));
			editor.MoveToCell("cell", 0, 1);
			Assert.That(new[] { Pack("cell", "TopAttach"), Pack("cell", "LeftAttach"), Pack("cell", "RightAttach") }, Is.EqualTo(new[] { null, "1", "2" }));
			editor.SetPacking("cell", "BottomAttach", "3");
			editor.DeleteLine("table", false, 1);
			Assert.That(new[] { Pack("cell", "BottomAttach"), editor.Find("table").Value("NRows") }, Is.EqualTo(new[] { "2", "2" }));
			editor.DeleteLine("table", true, 0);
			Assert.That(Pack("cell", "LeftAttach"), Is.Null);
			editor.DeleteLine("table", false, 0);
			Assert.That(Pack("cell", "BottomAttach"), Is.Null, "the cell becomes smaller");
			editor.InsertLine("table", false, 1);
			editor.DeleteLine("table", false, 0);
			Assert.That(Children("table"), Is.EqualTo("_"), "the elements of the line are deleted");
			Fails(() => editor.DeleteLine("table", true, 0), "last row");
		}

		[Test]
		public void NewEditAfterUndoClearsRedo()
		{
			editor.Delete("a");
			editor.Undo();
			Assert.That(editor.CanRedo);
			editor.Delete("b");
			Assert.That(editor.CanRedo, Is.False);
		}

		[Test]
		public void DescriptionListsPropertiesPackingAndEvents()
		{
			var list = PropertyList.Describe(editor.Find("a"), false, catalog, conventions, new Dictionary<string, string> { ["Relief"] = "Normal" });
			PropertyEntry Get(PropertyGroup group, string name) => list.Single(e => e.Group == group && e.Name == name);
			Assert.That(Get(PropertyGroup.Property, "Label").Value, Is.EqualTo("A"));
			Assert.That(Get(PropertyGroup.Property, "Type").Options, Does.Contain("TextAndIcon"));
			Assert.That(Get(PropertyGroup.Property, "Sensitive").Kind, Is.EqualTo(PropertyKind.Flag));
			Assert.That(Get(PropertyGroup.Property, "Relief").Value, Is.EqualTo("Normal"));
			Assert.That(Get(PropertyGroup.Property, "Relief").IsSet, Is.False);
			Assert.That(Get(PropertyGroup.Packing, "Expand").Value, Is.EqualTo("False"));
			Assert.That(Get(PropertyGroup.Event, "Clicked").IsUsual);
			Assert.That(list.Select(e => e.Name), Does.Not.Contain("MemberName").And.Not.Contain("AutoSize"));
		}
	}

	/// <summary>Controls of a library that tells Stetic about them.</summary>
	public class LibraryControlTests
	{
		private const string Library = "T|My.Gauge|Gtk.DrawingArea|0|1|\nL|Gtk.DrawingArea|0\nS|Level|0\nS|Caption|1\nS|Kind|0\nS|Shadow|0\nS|IsOn|0\nS|Total|0\n"
			+ "P|Caption|System.String|1\nP|IsOn|System.Boolean|1\nP|Kind|My.Kind|1\nP|Level|System.Int32|1\nP|Shadow|Gtk.ShadowType|1\nP|Total|System.Int32|0\n"
			+ "T|My.Kind|System.Enum|1|0|\nV|First|0\n"
			+ "T|My.Special|My.Gauge|0|1|\nL|My.Gauge|0\nS|Date|0\nP|Date|System.DateTime|1\n"
			+ "T|My.Holder|Gtk.EventBox|0|1|\nL|Gtk.EventBox|1\n"
			+ "T|My.Closed|Gtk.EventBox|0|1|\nL|Gtk.EventBox|0\n"
			+ "T|My.List|Gtk.ComboBox|0|1|\nL|Gtk.ComboBox|0\n"
			+ "T|My.Press|Gtk.Button|0|1|\nL|Gtk.Button|0\n";

		private TypeCatalog catalog;
		private SteticDocument document;
		private ViewEditor editor;

		[SetUp]
		public void SetUp()
		{
			catalog = new SnapshotTypeCatalog(new System.IO.StringReader(Fixture.Sample.Text("types.txt") + Library));
			document = SteticDocument.Parse("<stetic-interface><widget class=\"Gtk.Bin\" id=\"My.View\" design-size=\"300 200\"><property name=\"MemberName\" /><child><widget class=\"Gtk.VBox\" id=\"box\"><property name=\"MemberName\" /></widget></child></widget></stetic-interface>");
			editor = new ViewEditor(document, document.Views[0], catalog, new Conventions(document, catalog));
		}

		private string Values(string id) => string.Join(" ", editor.Find(id).Elements("property").Skip(1).Select(p => p.GetAttribute("name") + "=" + p.InnerText + (p.HasAttribute("translatable") ? "~" : "")));

		[Test]
		public void FirstValuesAreThoseOfStetic()
		{
			Assert.That(editor.Add("My.Gauge", "box"), Is.EqualTo("gauge1"));
			Assert.That(Values("gauge1"), Is.EqualTo("Level=0 Shadow=None IsOn=False"), "texts, unknown types and properties without a setter are not written");
			editor.Add("My.Special", "box");
			Assert.That(Values("special1"), Is.EqualTo("Level=0 Shadow=None IsOn=False Date=0"));
			editor.Add("My.Press", "box");
			Assert.That(Values("press1"), Is.EqualTo("CanFocus=True Type=TextOnly Label=press~ UseUnderline=True"));
			editor.Add("My.List", "box");
			Assert.That(Values("list1"), Does.StartWith("IsTextCombo=False"));
			Assert.That(ViewCodeGenerator.Generate(document.Views[0].Element, catalog).Code, Does.Contain("this.list1 = new global::My.List();"));
		}

		[Test]
		public void PropertiesKeepTheirOrderAndReset()
		{
			editor.Add("My.Gauge", "box");
			editor.SetProperty("gauge1", "Caption", "Text");
			editor.SetProperty("gauge1", "Level", "5");
			editor.SetProperty("gauge1", "Tooltip", "Hint");
			Assert.That(Values("gauge1"), Is.EqualTo("Tooltip=Hint~ Level=5 Caption=Text~ Shadow=None IsOn=False"));
			editor.SetProperty("gauge1", "Level", "0", true);
			Assert.That(Values("gauge1"), Does.Contain("Level=0"), "Stetic writes the default value too");
			editor.SetProperty("gauge1", "Level", "7");
			editor.ResetProperty("gauge1", "Level");
			editor.ResetProperty("gauge1", "Caption");
			Assert.That(Values("gauge1"), Is.EqualTo("Tooltip=Hint~ Level=0 Shadow=None IsOn=False"));
		}

		[Test]
		public void LibraryDecidesAboutContents()
		{
			editor.Add("My.Holder", "box");
			editor.Add("My.Closed", "box");
			Assert.That(editor.Accepts(editor.Find("holder1")) && !editor.Accepts(editor.Find("closed1")));
			editor.Add("Gtk.Label", "holder1/0");
			editor.Delete("label1");
			Assert.That(EmptySlot.Of(editor.Find("holder1")).Count, Is.EqualTo(1));
			Assert.That(EmptySlot.Of(editor.Find("closed1")), Is.Empty);
		}

		[Test]
		public void SnapshotKeepsTheLibrary()
		{
			foreach(var line in Library.Split('\n').Where(l => l.StartsWith("T|")))
				catalog.Find(line.Split('|')[1]);
			var writer = new System.IO.StringWriter();
			catalog.WriteSnapshot(writer);
			var copy = new SnapshotTypeCatalog(new System.IO.StringReader(writer.ToString()));
			Assert.That(copy.LibraryProperties("My.Special").Select(p => p.Name + p.IsTranslatable), Is.EqualTo(new[] { "LevelFalse", "CaptionTrue", "KindFalse", "ShadowFalse", "IsOnFalse", "DateFalse" }));
			Assert.That(copy.LibraryBase("My.Special"), Is.EqualTo("Gtk.DrawingArea"));
			Assert.That(copy.LibraryBase("Gtk.Label"), Is.Null);
		}
	}

	/// <summary>Edits of all views of the sample project.</summary>
	public class ViewEditorOnAllViewsTests
	{
		private readonly Fixture fixture = Fixture.Sample;
		private readonly TypeCatalog catalog = Fixture.Sample.NewCatalog();

		/// <summary>Removes each property and adds it again: its place must match the choice of MonoDevelop.</summary>
		[Test]
		public void PropertyOrderFollowsMonoDevelop()
		{
			var document = fixture.NewDocument();
			var conventions = new Conventions(document, catalog);
			int right = 0, total = 0;
			foreach(var widget in document.Views.SelectMany(v => Markup.Widgets(v.Element)).ToList()) {
				foreach(var owner in new[] { widget, (widget.ParentNode as XmlElement)?["packing"] }.Where(o => o != null)) {
					var names = owner.Elements("property").Select(p => p.GetAttribute("name")).ToList();
					if(names.Distinct().Count() != names.Count)
						continue;
					for(int i = 0; i < names.Count; i++) {
						var property = owner.Property(names[i]);
						owner.RemoveChild(property);
						var before = conventions.PropertyBefore(owner, names[i]);
						total++;
						if((before == null ? names.Count - 1 : owner.Elements("property").ToList().IndexOf(before)) == i)
							right++;
						owner.InsertBefore(property, owner.Elements("property").Skip(i).FirstOrDefault() ?? owner["child"]);
					}
				}
			}
			TestContext.WriteLine($"Correct: {right} of {total}");
			Assert.That((double)right / total, Is.GreaterThan(0.99));
		}

		/// <summary>Adds, moves and deletes an element in every view, then undoes everything.</summary>
		[Test]
		public void EveryViewSurvivesEditingAndUndo()
		{
			var results = Enumerable.Range(0, 4).AsParallel().WithDegreeOfParallelism(4).Select(EditPart).ToList();
			TestContext.WriteLine("Views checked: " + results.Sum());
			Assert.That(results.Sum(), Is.EqualTo(5));
		}

		private int EditPart(int part)
		{
			var document = fixture.NewDocument();
			var types = fixture.NewCatalog();
			var conventions = new Conventions(document, types);
			int edited = 0;
			foreach(var view in document.Views.Where((v, i) => i % 4 == part)) {
				string source = view.Element.OuterXml;
				var editor = new ViewEditor(document, view, types, conventions);
				var box = Markup.Widgets(view.Element).FirstOrDefault(w => types.Is(w.Class(), "Gtk.Box") && editor.Accepts(w) && w != view.Element && !((XmlElement)w.ParentNode).HasAttribute("internal-child"));
				if(box == null)
					continue;
				string boxId = box.Id();
				string button = editor.Add("Sample.Widgets.xButton", boxId, Place.Inside);
				string entry = editor.Add("Gtk.Entry", button, Place.Before);
				editor.SetProperty(button, "Label", "Check");
				editor.SetSignal(button, "Clicked", "OnTest");
				editor.MoveBy(button, -1000);
				string code = ViewCodeGenerator.Generate(view.Element, types).Code;
				Assert.That(code, Does.Contain("this." + button + ".Clicked +="), view.Id);
				editor.Delete(entry);
				editor.Delete(button);
				while(editor.CanUndo)
					editor.Undo();
				Assert.That(view.Element.OuterXml == source, view.Id);
				edited++;
			}
			Assert.That(document.ToBytes().SequenceEqual(fixture.Files["gui.stetic"]));
			return edited;
		}

		/// <summary>Added and deleted without undo: the source text remains, so there will be no extra lines in the git history.</summary>
		[Test]
		public void AddAndDeleteLeaveNoTrace()
		{
			var document = fixture.NewDocument();
			var view = document.FindView("Sample.Views.FilterView");
			var editor = new ViewEditor(document, view, catalog, new Conventions(document, catalog));
			string id = editor.Add("Gtk.Entry", "hbox1", Place.Inside);
			int index = EmptySlot.Children(editor.Find("hbox1")).FindIndex(c => c["widget"]?.Id() == id);
			editor.Delete(id);
			editor.Delete("hbox1/" + index);
			Assert.That(view.IsModified, Is.False);
		}
	}
}

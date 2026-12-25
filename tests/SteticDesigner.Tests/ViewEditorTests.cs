using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using NUnit.Framework;
using SteticDesigner.Core;

namespace SteticDesigner.Tests
{
	/// <summary>Правки на маленькой разметке: каждая проверяется результатом, отменой и повтором.</summary>
	public class ViewEditorTests
	{
		private static readonly TypeCatalog catalog = Fixture.Get("Sample").NewCatalog();
		private static readonly Conventions conventions = new Conventions(Fixture.Get("Sample").NewDocument(), catalog);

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
            <property name=""Label"" translatable=""yes"">А</property>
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
            <property name=""LabelProp"" translatable=""yes"">Б</property>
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

		/// <summary>Любой успешный тест правки заканчивается отменой до исходного текста и повтором.</summary>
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
				Assert.That(child.PreviousSibling?.Value, Is.EqualTo("\n" + new string(' ', (depth + 1) * 2)), "отступ перед " + child.OuterXml.Split('\n')[0]);
				AssertIndented(child, depth + 1);
			}
			if(element.ChildNodes.OfType<XmlElement>().Any())
				Assert.That(element.LastChild.Value, Is.EqualTo("\n" + new string(' ', depth * 2)));
		}

		private string Children(string id) => string.Join(" ", editor.Find(id).Elements("child").Select(c => c["widget"]?.Id() ?? "_"));
		private string Pack(string id, string name) => ((XmlElement)editor.Find(id).ParentNode)["packing"]?.Value(name);
		private string Names(string id) => string.Join(" ", editor.Find(id).Elements("property").Select(p => p.GetAttribute("name")));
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
			editor.SetProperty("a", "Label", "Новая");
			editor.SetProperty("a", "Sensitive", "False");
			Assert.That(Names("a"), Is.EqualTo("MemberName Sensitive CanFocus Type Label UseUnderline"));
			Assert.That(editor.Find("a").Property("Label").OuterXml, Is.EqualTo("<property name=\"Label\" translatable=\"yes\">Новая</property>"));
			editor.ResetProperty("a", "Sensitive");
			Assert.That(Names("a"), Does.Not.Contain("Sensitive"));
		}

		[Test]
		public void SameValueIsNotAnEdit()
		{
			editor.SetProperty("a", "Label", "А");
			Assert.That(editor.CanUndo, Is.False);
		}

		[Test]
		public void SpecialCharactersSurvive()
		{
			editor.SetProperty("b", "LabelProp", "<b>1 & 2</b>\n\"конец\"");
			Assert.That(SteticDocument.Parse(document.ToBytes()).Views[0].Element.SelectSingleNode("//widget[@id='b']/property[@name='LabelProp']").InnerText, Is.EqualTo("<b>1 & 2</b>\n\"конец\""));
		}

		[Test]
		public void WrongValueIsRejected()
		{
			Fails(() => editor.SetProperty("cell", "MaxLength", "много"), "MaxLength");
			Fails(() => editor.SetProperty("b", "Justify", "Вбок"), "Justify");
			Fails(() => editor.SetProperty("b", "MnemonicWidget", "никто"), "никто");
			Fails(() => editor.SetProperty("My.View", "DesignSize", "большой"), "двумя числами");
			editor.SetProperty("My.View", "DesignSize", "640 480");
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
			Fails(() => editor.SetSignal("a", "Clicked", "два слова"), "два слова");
		}

		[Test]
		public void RenameUpdatesReferences()
		{
			editor.Rename("a", "кнопка");
			Assert.That(editor.Find("b").Value("MnemonicWidget"), Is.EqualTo("кнопка"));
			Fails(() => editor.Rename("кнопка", "b"), "занято");
			Fails(() => editor.Rename("b", "1b"), "1b");
			Fails(() => editor.Rename("My.View", "X"), "класс");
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
			Assert.That(Children("table"), Is.EqualTo("_ _ cell " + first), "осталось две свободных ячейки, по заглушке на каждую");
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
			Assert.That(Children("table").Count(c => c == '_'), Is.EqualTo(2), "заглушек столько же, сколько свободных ячеек");
			Fails(() => editor.Add("Gtk.Label", "table/0,0"), "уже занято");
			Fails(() => editor.Delete("table/1,1"), "вместе со строкой");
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
			Assert.That(Children(box), Is.EqualTo(first + " " + last), "место, откуда ушёл элемент, исчезает");
			Assert.That(Pack(last, "Position"), Is.EqualTo("1"));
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
			Fails(() => editor.InsertEmpty("cell", true), "только в коробку");
		}

		[Test]
		public void PlacesOfOtherContainers()
		{
			editor.Add("Gtk.HPaned", "page1/0");
			Assert.That(Empty("hpaned1"), Is.EqualTo("hpaned1/0 hpaned1/1"));
			editor.Add("Gtk.Frame", "hpaned1/0");
			Assert.That(Empty("frame1"), Is.EqualTo("frame1/0"));
			editor.Add("Gtk.ScrolledWindow", "frame1/0");
			string label = editor.Add("Gtk.Label", "scrolledwindow1/0");
			Assert.That(Children("scrolledwindow1") + " " + Children("GtkViewport"), Is.EqualTo("GtkViewport " + label));
			Assert.That(Empty("scrolledwindow1") + Empty("frame1") + Empty("a"), Is.Empty);
			Fails(() => editor.Move("hpaned1", "frame1"), "внутрь него самого");
			editor.Delete("frame1");
			Fails(() => editor.Delete("hpaned1/0"), "Контейнер пуст");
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
			Assert.That(Children("tabs"), Is.EqualTo(id + " label1"));
			Fails(() => editor.Delete("label1"), "вместе со страницей");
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
			Assert.That(Children(scroll), Is.Empty);
		}

		[Test]
		public void ImpossiblePlacesAreRefused()
		{
			Fails(() => editor.Add("Gtk.Entry", "My.View", Place.Inside), "уже есть содержимое");
			Fails(() => editor.Add("Gtk.Entry", "a", Place.Inside), "не принимает");
			Fails(() => editor.Add("Gtk.Entry", "title1", Place.After), "место занято");
			Fails(() => editor.Add("Gtk.Window", "box"), "нельзя поместить");
			Fails(() => editor.Add("No.Such", "box"), "не найден");
			Fails(() => editor.Add("My.View", "box"), "самого себя");
			Fails(() => editor.Add("My.Outer", "box"), "самого себя");
			Fails(() => editor.Delete("My.View"), "Сам вид");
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
			Assert.That(Children("box") + " | " + Children("page1"), Is.EqualTo("tabs table a | b"));
			Assert.That(Pack("tabs", "Position"), Is.EqualTo("0"));
			editor.Move("a", "table");
			Assert.That(Pack("a", "Expand"), Is.Null);
			Assert.That(Pack("a", "XOptions"), Is.EqualTo("Fill"));
			editor.Move("cell", "b", Place.After);
			Assert.That(Pack("cell", "TopAttach"), Is.Null);
			Assert.That(Pack("cell", "Position"), Is.EqualTo("1"));
			Fails(() => editor.Move("tabs", "page1"), "внутрь него самого");
		}

		[Test]
		public void DeleteClearsReferencesAndPositions()
		{
			editor.Delete("a");
			Assert.That(Children("box"), Is.EqualTo("b table tabs"));
			Assert.That(Pack("b", "Position"), Is.EqualTo("0"));
			Assert.That(editor.Find("b").Property("MnemonicWidget"), Is.Null);
			editor.Delete("box");
			Assert.That(view.Element["child"], Is.Null);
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
			Fails(() => editor.Paste("просто текст", "box"), "буфере");
			Fails(() => editor.Paste("<a/>", "box"), "буфере");
		}

		[Test]
		public void PackingOptionsStayConsistent()
		{
			editor.SetPacking("cell", "XOptions", "Expand, Fill");
			Assert.That(new[] { Pack("cell", "XExpand"), Pack("cell", "XFill"), Pack("cell", "XShrink"), Pack("cell", "AutoSize") }, Is.EqualTo(new[] { "True", "True", "False", "False" }));
			editor.SetPacking("cell", "RightAttach", "4");
			Assert.That(editor.Find("table").Value("NColumns"), Is.EqualTo("4"));
			Fails(() => editor.SetPacking("cell", "TopAttach", "5"), "больше начала");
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
			Fails(() => editor.DeleteLine("table", true, 1), "cell");
			editor.DeleteLine("table", true, 0);
			Assert.That(Pack("cell", "LeftAttach"), Is.Null);
			Fails(() => editor.DeleteLine("table", true, 0), "последняя");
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
			Assert.That(Get(PropertyGroup.Property, "Label").Value, Is.EqualTo("А"));
			Assert.That(Get(PropertyGroup.Property, "Type").Options, Does.Contain("TextAndIcon"));
			Assert.That(Get(PropertyGroup.Property, "Sensitive").Kind, Is.EqualTo(PropertyKind.Flag));
			Assert.That(Get(PropertyGroup.Property, "Relief").Value, Is.EqualTo("Normal"));
			Assert.That(Get(PropertyGroup.Property, "Relief").IsSet, Is.False);
			Assert.That(Get(PropertyGroup.Packing, "Expand").Value, Is.EqualTo("False"));
			Assert.That(Get(PropertyGroup.Event, "Clicked").IsUsual);
			Assert.That(list.Select(e => e.Name), Does.Not.Contain("MemberName").And.Not.Contain("AutoSize"));
		}
	}

	/// <summary>Правки на всех видах настоящего проекта.</summary>
	public class ViewEditorOnRealViewsTests
	{
		private readonly Fixture fixture = Fixture.Get("Sample");
		private readonly TypeCatalog catalog = Fixture.Get("Sample").NewCatalog();

		/// <summary>Удаляем каждое свойство и добавляем снова: место должно совпасть с выбором MonoDevelop.</summary>
		[Test]
		public void PropertyOrderFollowsMonoDevelop()
		{
			var document = fixture.NewDocument();
			var conventions = new Conventions(document, catalog);
			int right = 0, total = 0;
			foreach(var widget in document.Views.Where((v, i) => i % 5 == 0).SelectMany(v => Markup.Widgets(v.Element)).ToList()) {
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
			TestContext.WriteLine($"Верно {right} из {total}");
			Assert.That((double)right / total, Is.GreaterThan(0.99));
		}

		/// <summary>В каждый вид добавляем, переносим и удаляем элемент, затем отменяем всё.</summary>
		[Test]
		public void EveryViewSurvivesEditingAndUndo()
		{
			var results = Enumerable.Range(0, 4).AsParallel().WithDegreeOfParallelism(4).Select(EditPart).ToList();
			TestContext.WriteLine("Проверено видов: " + results.Sum());
			Assert.That(results.Sum(), Is.GreaterThan(500));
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
				editor.SetProperty(button, "Label", "Проверка");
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

		/// <summary>Добавили и удалили без отмены: остаётся исходный текст, лишних строк в истории git не будет.</summary>
		[Test]
		public void AddAndDeleteLeaveNoTrace()
		{
			var document = fixture.NewDocument();
			var view = document.FindView("Sample.OrderDialog");
			var editor = new ViewEditor(document, view, catalog, new Conventions(document, catalog));
			editor.Delete(editor.Add("Gtk.Entry", "hbox1", Place.Inside));
			Assert.That(view.IsModified, Is.False);
		}
	}
}

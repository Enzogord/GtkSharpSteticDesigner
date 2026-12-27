using System;
using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The generator rules one by one, on small markup.</summary>
	public class GeneratorTests
	{
		private readonly TypeCatalog catalog = Fixture.Get("Sample").NewCatalog();

		private GeneratedView Generate(string content, string type = "Gtk.Bin", string version = "2.12", string id = "My.View")
		{
			string xml = "<stetic-interface><configuration>" + (version == null ? "" : "<target-gtk-version>" + version + "</target-gtk-version>")
				+ "</configuration><widget class=\"" + type + "\" id=\"" + id + "\" design-size=\"300 200\">" + content + "</widget></stetic-interface>";
			return ViewCodeGenerator.Generate(SteticDocument.Parse(xml).Views[0].Element, catalog);
		}

		private static string Widget(string type, string id, string content = "") => "<widget class=\"" + type + "\" id=\"" + id + "\">" + content + "</widget>";
		private static string Child(string widget, string packing = "") => "<child>" + widget + (packing == "" ? "" : "<packing>" + packing + "</packing>") + "</child>";
		private static string P(string name, string value, string attributes = "") => "<property name=\"" + name + "\" " + attributes + ">" + value + "</property>";
		private static string Signal(string name, string handler) => "<signal name=\"" + name + "\" handler=\"" + handler + "\" />";

		private string Single(string type, string properties) => Generate(Child(Widget(type, "x", properties))).Code;

		private static void InOrder(string code, params string[] parts)
		{
			int position = -1;
			foreach(var part in parts) {
				int next = code.IndexOf(part, position + 1, StringComparison.Ordinal);
				Assert.That(next, Is.GreaterThan(position), "Missing or out of place: " + part + "\n" + code);
				position = next;
			}
		}

		[TestCase("Gtk.Entry", "IsEditable", "True", "this.x.IsEditable = true;")]
		[TestCase("Gtk.Entry", "MaxLength", "12", "this.x.MaxLength = 12;")]
		[TestCase("Gtk.Entry", "InvisibleChar", "●", "this.x.InvisibleChar = '●';")]
		[TestCase("Gtk.VBox", "BorderWidth", "6", "this.x.BorderWidth = ((uint)(6));")]
		[TestCase("Gtk.Label", "Xalign", "0.5", "this.x.Xalign = 0.5F;")]
		[TestCase("Gtk.SpinButton", "ClimbRate", "1.5", "this.x.ClimbRate = 1.5D;")]
		[TestCase("Gtk.Label", "Justify", "Center", "this.x.Justify = ((global::Gtk.Justification)(2));")]
		[TestCase("Gtk.Entry", "Events", "ButtonPressMask, ButtonReleaseMask", "this.x.Events = ((global::Gdk.EventMask)(768));")]
		[TestCase("Gtk.Entry", "Text", "a\"b\\c", "this.x.Text = \"a\\\"b\\\\c\";")]
		[TestCase("Gtk.Image", "Pixbuf", "stock:gtk-add Menu", "global::Stetic.IconLoader.LoadIcon(this, \"gtk-add\", global::Gtk.IconSize.Menu)")]
		[TestCase("Gtk.Image", "Pixbuf", "resource:a.b.png", "global::Gdk.Pixbuf.LoadFromResource(\"a.b.png\")")]
		[TestCase("Gtk.SpinButton", "PageIncrement", "10", "this.x.Adjustment.PageIncrement = 10D;")]
		public void ValueIsWrittenByPropertyType(string type, string name, string value, string expected) =>
			Assert.That(Single(type, P(name, value)), Does.Contain(expected));

		[Test]
		public void NameThatIsAWordOfTheLanguageIsEscaped()
		{
			string code = Generate(Child(Widget("Gtk.Entry", "class"))).Code;
			InOrder(code, "private global::Gtk.Entry @class;", "this.@class = new global::Gtk.Entry();", "this.@class.Name = \"class\";", "this.Add(this.@class);");
		}

		[Test]
		public void SharedGroupOfActionsHasItsOwnClass()
		{
			var document = SteticDocument.Parse("<stetic-interface><configuration /><action-group name=\"Shared\"><action id=\"act1\"><property name=\"Type\">Action</property>"
				+ "<property name=\"Label\" translatable=\"yes\">Open</property></action></action-group></stetic-interface>");
			InOrder(ViewCodeGenerator.Generate(document.SharedGroups.Single(), catalog).Code, "public partial class Shared", "private global::Gtk.Action act1;", "public virtual void Build()", "this.act1 = new global::Gtk.Action(\"act1\"", "this.Add(this.act1, null);");
			InOrder(SharedCodeGenerator.Generate(document), "private static global::Gtk.ActionGroup group1;", "if ((name == \"Shared\"))", "global::Stetic.ActionGroups.group1 = new Shared();", "return null;");
		}

		[Test]
		public void TranslatableTextGoesThroughCatalog()
		{
			Assert.That(Single("Gtk.Label", P("LabelProp", "Name", "translatable=\"yes\"")), Does.Contain("LabelProp = global::Mono.Unix.Catalog.GetString(\"Name\");"));
			Assert.That(Single("Gtk.Label", P("LabelProp", "", "translatable=\"yes\"")), Does.Contain("LabelProp = \"\";"));
			Assert.That(Single("Gtk.Label", P("LabelProp", "menu|Name", "translatable=\"yes\" context=\"yes\"")), Does.Contain("GetString(\"Name\")"));
		}

		[Test]
		public void LongTextKeepsItsValue()
		{
			foreach(int length in new[] { 80, 81, 82, 255, 256, 1500, 1501 }) {
				string value = string.Concat(Enumerable.Range(0, length).Select(i => (char)('\u0430' + i % 30)));
				string code = Single("Gtk.Label", P("LabelProp", value));
				Assert.That(CodeComparer.Normalize(code), Does.Contain("this.x.LabelProp=\"" + value + "\""), "length " + length);
			}
		}

		[Test]
		public void UnknownPropertyAndBadValueDoNotReachTheCode()
		{
			var result = Generate(Child(Widget("Gtk.Entry", "x", P("NoSuchProperty", "1") + P("MaxLength", "many"))));
			Assert.That(result.Code, Does.Not.Contain("NoSuchProperty").And.Not.Contain("MaxLength"));
			Assert.That(result.Warnings.Single(), Does.Contain("MaxLength"));
		}

		[Test]
		public void NameFollowsCommonProperties() =>
			InOrder(Single("Gtk.Entry", P("CanFocus", "True") + P("IsEditable", "True")), ".CanFocus =", ".Name =", ".IsEditable =");

		[Test]
		public void ConstructorArguments()
		{
			Assert.That(Single("Gtk.Table", P("NRows", "3")), Does.Contain("new global::Gtk.Table(((uint)(3)), ((uint)(1)), false);"));
			Assert.That(Single("Gtk.SpinButton", P("Upper", "50")), Does.Contain("new global::Gtk.SpinButton(0D, 50D, 1D);"));
			Assert.That(Single("Gtk.Expander", ""), Does.Contain("new global::Gtk.Expander(null);"));
			Assert.That(Single("Gtk.ComboBox", P("IsTextCombo", "True") + P("Items", "a\nb")), Does.Contain("global::Gtk.ComboBox.NewText();").And.Contain("AppendText(global::Mono.Unix.Catalog.GetString(\"a\"));").And.Contain("AppendText(global::Mono.Unix.Catalog.GetString(\"b\"));"));
		}

		[Test]
		public void PackingUsesClassOfTheContainer()
		{
			string box = Generate(Child(Widget("Gtk.VBox", "box", Child(Widget("Gtk.Entry", "x"), P("Position", "2") + P("AutoSize", "True") + P("Expand", "False"))))).Code;
			InOrder(box, "// Container child box.Gtk.Box+BoxChild", "this.box.Add(this.x);", "global::Gtk.Box.BoxChild w1 =", "w1.Position = 2;", "w1.Expand = false;");
			Assert.That(box, Does.Not.Contain("AutoSize"));

			string table = Generate(Child(Widget("Sample.Widgets.xTable", "t", Child(Widget("Gtk.Entry", "x"), P("LeftAttach", "1") + P("XOptions", "0"))))).Code;
			Assert.That(table, Does.Contain("global::Gtk.Table.TableChild w1 =").And.Contain("w1.LeftAttach = ((uint)(1));").And.Contain("w1.XOptions = ((global::Gtk.AttachOptions)(0));"));
		}

		[Test]
		public void PackingNumberIsSpentEvenWhenNothingIsWritten()
		{
			string code = Generate(Child(Widget("Gtk.VBox", "box", Child(Widget("Gtk.Entry", "a")) + Child(Widget("Gtk.Entry", "b"), P("Position", "1"))))).Code;
			Assert.That(code, Does.Contain("BoxChild w2 =").And.Not.Contain("w1"));
		}

		[Test]
		public void ButtonKinds()
		{
			InOrder(Single("Gtk.Button", P("Type", "TextAndIcon") + P("Icon", "stock:gtk-add Menu") + P("Label", "Yes", "translatable=\"yes\"")),
				"this.x.Label = global::Mono.Unix.Catalog.GetString(\"Yes\");", "global::Gtk.Image w1 = new global::Gtk.Image();", "w1.Pixbuf =", "this.x.Image = w1;");
			InOrder(Single("Gtk.Button", P("UseStock", "True") + P("Type", "StockItem") + P("StockId", "gtk-ok")),
				"this.x.UseStock = true;", "this.x.UseUnderline = true;", "this.x.Label = \"gtk-ok\";");
			Assert.That(Single("Gtk.Button", P("Type", "TextAndIcon")), Does.Contain("this.x.Image = w1;").And.Not.Contain("Pixbuf"));
		}

		[Test]
		public void RadioButtonsShareGroup()
		{
			string code = Generate(Child(Widget("Gtk.VBox", "box",
				Child(Widget("Gtk.RadioButton", "a", P("Active", "True") + P("Group", "g"))) + Child(Widget("Gtk.RadioButton", "b", P("Active", "True") + P("Group", "g")))))).Code;
			InOrder(code, "this.a.Group = new global::GLib.SList(global::System.IntPtr.Zero);", "this.b.Group = this.a.Group;");
			Assert.That(code, Does.Not.Contain("this.a.Active"));
		}

		[Test]
		public void NotebookTabs()
		{
			string tab = P("type", "tab");
			string code = Generate(Child(Widget("Gtk.Notebook", "n", Child(Widget("Gtk.Entry", "page")) + Child(Widget("Gtk.Label", "title"), tab) + Child(Widget("Gtk.Label", "empty"), tab)))).Code;
			InOrder(code, "this.n.Add(this.page);", "// Notebook tab", "this.n.SetTabLabel(this.page, this.title);", "this.title.ShowAll();",
				"// Notebook tab", "global::Gtk.Label w2 = new global::Gtk.Label();", "this.n.Add(w2);", "this.n.SetTabLabel(w2, this.empty);");
		}

		[Test]
		public void FrameLabelAndViewport()
		{
			Assert.That(Generate(Child(Widget("Gtk.Frame", "f", Child(Widget("Gtk.Label", "l"), P("type", "label_item"))))).Code, Does.Contain("this.f.LabelWidget = this.l;"));
			string code = Generate(Child(Widget("Gtk.ScrolledWindow", "s", Child(Widget("Gtk.Viewport", "v", Child(Widget("Gtk.VBox", "box"))))))).Code;
			InOrder(code, "global::Gtk.Viewport w1 = new global::Gtk.Viewport();", "w1.Add(this.box);", "this.s.Add(w1);");
			Assert.That(code, Does.Not.Contain("this.v"));
		}

		[Test]
		public void DialogButtonsAndSize()
		{
			string code = Generate("<child internal-child=\"VBox\">" + Widget("Gtk.VBox", "vb", "<child internal-child=\"ActionArea\">"
				+ Widget("Gtk.HButtonBox", "area", Child(Widget("Gtk.Button", "ok", P("ResponseId", "-5")))) + "</child>") + "</child>", "Gtk.Dialog").Code;
			InOrder(code, "// Internal child My.View.VBox", "global::Gtk.VBox w1 = this.VBox;", "global::Gtk.HButtonBox w2 = w1.ActionArea;",
				"this.AddActionWidget(this.ok, -5);", "this.DefaultWidth = 300;", "this.DefaultHeight = 200;");
		}

		[Test]
		public void VisibilityIsAppliedAfterBuild()
		{
			InOrder(Generate(Child(Widget("Gtk.Entry", "x", P("Visible", "False")))).Code, "this.Child.ShowAll();", "this.x.Hide();", "this.Show();");
			Assert.That(Generate(P("Visible", "False")).Code, Does.Contain("this.Hide();").And.Not.Contain("this.Show();"));
		}

		[Test]
		public void SignalsFollowGtkChildOrder()
		{
			string Button(string id) => Widget("Gtk.Button", id, Signal("Clicked", "On" + id));
			string end = P("PackType", "End");
			string box = Generate(Child(Widget("Gtk.HBox", "b", Child(Button("e1"), end) + Child(Button("s1")) + Child(Button("e2"), end) + Child(Button("s2"))))).Code;
			InOrder(box, "this.s1.Clicked += new global::System.EventHandler(this.Ons1);", "this.s2.Clicked", "this.e2.Clicked", "this.e1.Clicked");
			InOrder(Generate(Child(Widget("Gtk.Table", "t", Child(Button("a")) + Child(Button("b"))))).Code, "this.b.Clicked", "this.a.Clicked");
		}

		[Test]
		public void MissingEventStopsGeneration() =>
			Assert.That(Assert.Throws<GenerationException>(() => Generate(Child(Widget("Gtk.Entry", "x", Signal("Vanished", "OnVanished"))))).Message, Does.Contain("Vanished").And.Contain("x"));

		[Test]
		public void MissingTypeStopsGeneration() =>
			Assert.That(Assert.Throws<GenerationException>(() => Generate(Child(Widget("No.Such", "x")))).Message, Does.Contain("No.Such"));

		[Test]
		public void ActionsMenuAndToolbar()
		{
			string action(string id, string properties, string signal = "") => "<action id=\"" + id + "\">" + properties + signal + "</action>";
			string code = Generate("<action-group name=\"Default\">" + action("open", P("Type", "Action") + P("Label", "Open") + P("StockId", "gtk-open"), Signal("Activated", "OnOpen"))
				+ action("r1", P("Type", "Radio") + P("Group", "g") + P("Value", "0")) + action("r2", P("Type", "Radio") + P("Group", "g") + P("Value", "1")) + "</action-group>"
				+ Child(Widget("Gtk.Toolbar", "bar", P("ButtonStyle", "Icons") + "<node name=\"bar\" type=\"Toolbar\"><node type=\"Toolitem\" action=\"open\" /></node>"))).Code;
			InOrder(code, "private global::Gtk.UIManager UIManager;", "Stetic.BinContainer w1 = global::Stetic.BinContainer.Attach(this);", "this.UIManager = new global::Gtk.UIManager();",
				"global::Gtk.ActionGroup w2 = new global::Gtk.ActionGroup(\"Default\");",
				"this.open = new global::Gtk.Action(\"open\", global::Mono.Unix.Catalog.GetString(\"Open\"), null, \"gtk-open\");", "w2.Add(this.open, null);",
				"this.r2 = new global::Gtk.RadioAction(\"r2\", null, null, null, 1);", "this.r2.Group = this.r1.Group;", "this.UIManager.InsertActionGroup(w2, 0);",
				"this.bar = ((global::Gtk.Toolbar)(this.UIManager.GetWidget(\"/bar\")));", "this.bar.ToolbarStyle = ((global::Gtk.ToolbarStyle)(0));", "w1.SetUiManager(UIManager);",
				"this.open.Activated += new global::System.EventHandler(this.OnOpen);");
			Assert.That(CodeComparer.Normalize(code), Does.Contain("this.UIManager.AddUiFromString(\"<ui><toolbar name='bar'><toolitem name='open' action='open'/></toolbar></ui>\")"));
		}

		[Test]
		public void TooltipsDependOnTargetVersion()
		{
			string content = Child(Widget("Gtk.VBox", "b", Child(Widget("Gtk.Entry", "x", P("Tooltip", "one"))) + Child(Widget("Gtk.Entry", "y", P("Tooltip", "two")))));
			Assert.That(Generate(content).Code, Does.Contain("this.x.TooltipMarkup = \"one\";"));
			string old = Generate(content, version: null).Code;
			InOrder(old, "global::Gtk.Tooltips w1 = new Gtk.Tooltips();", "w1.SetTip(this.x, \"one\", \"one\");", "w1.SetTip(this.y, \"two\", \"two\");");
		}

		[Test]
		public void ClassHeader()
		{
			Assert.That(Generate("").Code, Does.StartWith("\n// This file has been generated by the GUI designer. Do not modify.\nnamespace My\n{\n\tpublic partial class View\n\t{\n"));
			Assert.That(Generate(P("GeneratePublic", "False")).Code, Does.Contain("internal partial class View"));
			Assert.That(Generate("", id: "Window").Code, Does.Contain("Do not modify.\npublic partial class Window\n{\n\tprotected virtual void Build()"));
		}
	}
}

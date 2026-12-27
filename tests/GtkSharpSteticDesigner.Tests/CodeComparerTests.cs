using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The comparison with the original is worth exactly as much as this comparer.</summary>
	public class CodeComparerTests
	{
		[TestCase("a = 1;", "a  =\n1; // note")]
		[TestCase("a = \"onetwo\";", "a = \"one\" +\n\t\"two\";")]
		[TestCase("a = @\"x\"\"y\nz\";", "a = \"x\\\"y\\nz\";")]
		[TestCase("a = \"it's\";", "a = \"it\\'s\";")]
		[TestCase("global::Gtk.Box w3 = b; w3.X = 1;", "Gtk.Box w7 = b; w7.X = 1;")]
		[TestCase("a.Group = new S(); b.Group = a.Group; c.Group = b.Group;", "a.Group = new S(); b.Group = a.Group; c.Group = a.Group;")]
		public void Equivalent(string left, string right) => Assert.That(CodeComparer.Differences(left, right), Is.Empty);

		[TestCase("a.X = 1; b.X = 1; c.X = 1;", "a.X = 2; b.X = 1; c.X = 2;", "-a.X=1|+a.X=2|-c.X=1|+c.X=2")]
		[TestCase("a.X = 1; a.Y = 1; b.X = 1;", "a.X = 2; a.Y = 2; b.X = 2;", "-a.X=1|+a.X=2|-a.Y=1|+a.Y=2|-b.X=1|+b.X=2")]
		[TestCase("a.X = 1; b.X = 1;", "a.X = 2; a.Z = 3; b.X = 2;", "-a.X=1|+a.X=2|+a.Z=3|-b.X=1|+b.X=2")]
		[TestCase("a.X = 1; k = 0; m = 0;", "k = 0; m = 0; a.X = 2;", "-a.X=1|+a.X=2")]
		[TestCase("a = 1; b = 2; c = 3;", "b = 2; a = 1; c = 4;", "-c=3|+c=4")]
		[TestCase("w1.P = 1; w2.P = 1;", "w1.P = 1; w2.P = 2;", "-w2.P=1|+w2.P=2")]
		[TestCase("private Gtk.Label a; x = 1;", "private Gtk.Entry a; x = 1;", "-private Gtk.Label a|+private Gtk.Entry a")]
		[TestCase("this.a.Text = \"p=q\";", "this.a.Text = \"r=s\";", "-this.a.Text=\"p=q\"|+this.a.Text=\"r=s\"")]
		public void ChangesFollowTheCode(string left, string right, string expected) => Assert.That(string.Join("|", CodeComparer.Ordered(left, right)), Is.EqualTo(expected));

		[Test]
		public void ChangesHaveNumbersOfCodeLines()
		{
			string left = "// comment\r\nclass A\r\n{\r\n\ta = \"x\" +\r\n\t\t\"y\";\r\n\tb = 1; c = 1;\r\n}", right = "class A\n{\n\ta = \"z\";\n\t// more\n\tb = 1;\n\n\tc = 2;\n}";
			Assert.That(CodeComparer.Ordered(left, right).Select(l => l.Number + l.ToString()), Is.EqualTo(new[] { "4-a=\"xy\"", "3+a=\"z\"", "6-c=1", "7+c=2" }));
			Assert.That(CodeComparer.Moved("a = 1;\nb = 2;", "b = 2;\na = 1;").Select(l => l.Number + l.ToString()), Is.EqualTo(new[] { "1-a=1", "1 b=2", "2+a=1" }));
			Assert.That(CodeComparer.Ordered("", "a = 1;").Last().Number, Is.EqualTo(1));
		}

		[TestCase("a = 1; b = 2;", "b = 2; a = 1;", "-a=1| b=2|+a=1")]
		[TestCase("w1.X = 1; w2.X = 2;", "w1.X = 1; w1.X = 2;", " w1.X=1|-w2.X=2|+w1.X=2")]
		[TestCase("a = 1;", "a = 1;", "")]
		public void MovedStatementsAreShown(string left, string right, string expected) => Assert.That(string.Join("|", CodeComparer.Moved(left, right)), Is.EqualTo(expected));

		[TestCase("a = 1;", "a = 2;")]
		[TestCase("a = \"x y\";", "a = \"xy\";")]
		[TestCase("a = \"// x\";", "a = \"\";")]
		[TestCase("a = 1; b = 2;", "b = 2; a = 1;")]
		[TestCase("a = 1; a = 1;", "a = 1;")]
		[TestCase("a.Click += b;", "a.Click = b;")]
		[TestCase("a = \"x\" + b;", "a = \"xb\";")]
		[TestCase("a = \"$1\";", "a = \"$2\";")]
		[TestCase("w1.X = 1; w2.X = 2;", "w1.X = 1; w1.X = 2;")]
		[TestCase("a.Group = new S(); x.Group = new S(); b.Group = a.Group;", "a.Group = new S(); x.Group = new S(); b.Group = x.Group;")]
		public void Different(string left, string right) => Assert.That(CodeComparer.Differences(left, right), Is.Not.Empty);
	}
}

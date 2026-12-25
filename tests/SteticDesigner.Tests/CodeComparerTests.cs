using NUnit.Framework;
using SteticDesigner.Core;

namespace SteticDesigner.Tests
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

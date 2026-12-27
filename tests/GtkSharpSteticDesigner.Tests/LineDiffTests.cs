using System;
using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class LineDiffTests
	{
		private static string Show(string before, string after, Func<string, string> key = null) =>
			string.Join("\n", LineDiff.Compare(before, after, key).Select(l => " +-"[(int)l.Change] + l.Text));

		[TestCase("a\nb\nc", "a\nb\nc", " a\n b\n c")]
		[TestCase("a\nb\nc", "a\nx\nc", " a\n-b\n+x\n c")]
		[TestCase("a\r\nb\r\n", "a\nb\n", " a\n b\n ")]
		[TestCase("", "a", "-\n+a")]
		[TestCase("a\nb", "b\nc", "-a\n b\n+c")]
		[TestCase("a\nb\nc\nd", "x\nb\ny\nz\nd", "-a\n+x\n b\n-c\n+y\n+z\n d")]
		public void ChangesAreFound(string before, string after, string expected) => Assert.That(Show(before, after), Is.EqualTo(expected));

		[Test]
		public void AddedElementIsMarkedFromItsFirstLineToItsLast()
		{
			string first = "  <child>\n    <a />\n  </child>\n", second = "  <child>\n    <b />\n  </child>\n";
			Assert.That(Show("<w>\n" + first + "</w>", "<w>\n" + first + second + "</w>"), Is.EqualTo(" <w>\n   <child>\n     <a />\n   </child>\n+  <child>\n+    <b />\n+  </child>\n </w>"));
			Assert.That(Show("<w>\n" + first + second + "</w>", "<w>\n" + second + "</w>"), Is.EqualTo(" <w>\n-  <child>\n-    <a />\n-  </child>\n   <child>\n     <b />\n   </child>\n </w>"));
		}

		[Test]
		public void KeyHidesUnimportantDifferences() => Assert.That(Show("A\nb", "a\nc", l => l.ToLowerInvariant()), Is.EqualTo(" a\n-b\n+c"));

		/// <summary>Whatever the texts are, both of them can be restored from the result.</summary>
		[Test]
		public void BothTextsCanBeRestored()
		{
			var random = new Random(5);
			for(int run = 0; run < 3000; run++) {
				string Text(int letters) => string.Join("\n", Enumerable.Range(0, random.Next(0, 25)).Select(i => new string(' ', random.Next(2)) + (char)('a' + random.Next(letters))));
				int alphabet = random.Next(1, 6);
				string before = Text(alphabet), after = Text(alphabet);
				var lines = LineDiff.Compare(before, after);
				string Join(LineChange without) => string.Join("\n", lines.Where(l => l.Change != without).Select(l => l.Text));
				Assert.That(Join(LineChange.Added), Is.EqualTo(before));
				Assert.That(Join(LineChange.Removed), Is.EqualTo(after));
			}
		}

		[Test]
		public void CompletelyDifferentTextsAreComparedQuickly()
		{
			string before = string.Join("\n", Enumerable.Range(0, 5000).Select(i => "a" + i)), after = string.Join("\n", Enumerable.Range(0, 5000).Select(i => "b" + i));
			var watch = System.Diagnostics.Stopwatch.StartNew();
			Assert.That(LineDiff.Compare(before, after).Count, Is.EqualTo(10000));
			Assert.That(watch.ElapsedMilliseconds, Is.LessThan(2000));
		}
	}
}

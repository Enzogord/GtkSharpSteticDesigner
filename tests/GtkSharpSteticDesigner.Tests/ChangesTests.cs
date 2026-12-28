using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class ViewChangesTests
	{
		private static string Child(string id, int position, string label = "a") =>
			"<child><widget class=\"Gtk.Label\" id=\"" + id + "\"><property name=\"LabelProp\">" + label + "</property></widget><packing><property name=\"Position\">" + position + "</property></packing></child>";

		private static string Box(params string[] children) => "<widget class=\"Gtk.Bin\" id=\"View\">\r\n  " + string.Join("\r\n  ", children) + "\r\n</widget>";

		private static ViewChanges Compare(string before, string after)
		{
			var document = new XmlDocument { PreserveWhitespace = true };
			document.LoadXml(after);
			return ViewChanges.Compare(before, document.DocumentElement);
		}

		private static string Marks(ViewChanges changes) => string.Join(" ", changes.Elements.OrderBy(e => e.Key).Select(e => e.Key + "=" + e.Value).Concat(changes.Removed.Select(r => "-" + r)));

		[Test]
		public void OnlyWhatReallyDiffersIsMarked()
		{
			string before = Box(Child("one", 0), Child("two", 1));
			Assert.That(Marks(Compare(before, before.Replace("\r\n  ", ""))), Is.Empty);
			Assert.That(Marks(Compare(before, Box(Child("first", 0), Child("one", 1), Child("two", 2)))), Is.EqualTo("first=Added"), "the neighbours only move");
			Assert.That(Marks(Compare(before, Box(Child("one", 0, "b")))), Is.EqualTo("one=Changed -two"));
			Assert.That(Marks(Compare(before, Box(Child("two", 0), Child("one", 1)))), Does.Contain("two=Changed"));
			Assert.That(Marks(Compare("", before)), Is.EqualTo("one=Added two=Added View=Added"));
		}
	}

	public partial class SolutionTests
	{
		[Test]
		public async Task SavedChangesAreShownSinceTheLastCommit()
		{
			await CommitGeneratedCodeAsync();
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Assert.That(model.ViewChanges.Elements, Is.Empty);
			Assert.That(await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Changed text");
				return null;
			}), model.Error);
			Assert.That(await model.SaveAsync(), model.Error);
			await model.ShowAsync("App.Third");

			Assert.That(model.ViewChanges.Elements["label1"], Is.EqualTo(ElementChange.Changed));
			Assert.That(model.Root.All().Single(n => n.Id == "label1").Change, Is.EqualTo("changed"));
			Assert.That(model.BaselineMarkupText, Does.Not.Contain("Changed text"));
			Assert.That(model.BaselineCodeText, Does.Not.Contain("Changed text").And.Contain("class Third"));
			Assert.That(model.CodeText, Does.Contain("Changed text"));

			await model.SetCompareWithCommitAsync(false);
			Assert.That(model.ViewChanges.Elements, Is.Empty, "nothing is unsaved");
			Assert.That(model.BaselineMarkupText, Does.Contain("Changed text"));
			await model.SetCompareWithCommitAsync(true);
			Assert.That(model.Root.All().Single(n => n.Id == "label1").Change, Is.EqualTo("changed"));
			model.SetShowChanges(false);
			Assert.That(model.Root.All().Single(n => n.Id == "label1").Change, Is.Empty);
		}

		[Test]
		public async Task FilesOutsideOfGitAreComparedWithTheSavedOnes()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Assert.That(model.BaselineMarkupText, Is.EqualTo(model.SavedMarkupText));
			Assert.That(model.ViewChanges.Elements, Is.Empty);
		}
	}
}

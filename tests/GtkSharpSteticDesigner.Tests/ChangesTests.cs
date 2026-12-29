using System.Threading.Tasks;
using NUnit.Framework;

namespace GtkSharpSteticDesigner.Tests
{
	public partial class SolutionTests
	{
		[Test]
		public async Task SavedChangesAreShownSinceTheLastCommit()
		{
			await CommitGeneratedCodeAsync();
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Assert.That(await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Changed text");
				return null;
			}), model.Error);
			Assert.That(await model.SaveAsync(), model.Error);
			await model.ShowAsync("App.Third");

			Assert.That(new[] { model.HasCommittedMarkup, model.HasCommittedCode }, Is.All.True);
			Assert.That(model.BaselineMarkupText, Does.Not.Contain("Changed text"));
			Assert.That(model.BaselineCodeText, Does.Not.Contain("Changed text").And.Contain("class Third"));
			Assert.That(model.CodeText, Does.Contain("Changed text"));

			model.SetCompareWithCommit(false);
			Assert.That(model.BaselineMarkupText, Does.Contain(">Third<"), "what the save has changed");
			Assert.That(model.BaselineCodeText, Does.Contain("\"Third\""));

			async Task Edit(string text) => Assert.That(await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", text);
				return null;
			}), model.Error);
			await Edit("Second save");
			Assert.That(model.BaselineMarkupText, Does.Contain(">Third<"), "not saved yet, the last save is the same");
			Assert.That(await model.SaveAsync(), model.Error);
			await Edit("Unsaved");
			Assert.That(model.BaselineMarkupText, Does.Contain(">Changed text<"));
			Assert.That(model.BaselineCodeText, Does.Contain("\"Changed text\""));
			Assert.That(model.CodeText, Does.Contain("\"Unsaved\""));

			await model.ShowAsync("App.Other");
			Assert.That(model.BaselineMarkupText, Is.EqualTo(model.SavedMarkupText), "this view has not been saved");
		}

		[Test]
		public async Task FilesOutsideOfGitAreComparedWithTheSavedOnes()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Assert.That(model.HasCommittedMarkup, Is.False);
			Assert.That(model.BaselineMarkupText, Is.EqualTo(model.SavedMarkupText));
		}
	}
}

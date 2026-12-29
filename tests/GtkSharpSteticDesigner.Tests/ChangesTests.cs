using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public partial class SolutionTests
	{
		/// <summary>The lines marked on the Stetic and Code tabs.</summary>
		private string[] MarkedChanges(bool isCode) => LineDiff.Compare(isCode ? model.BaselineCodeText : model.BaselineMarkupText, isCode ? model.ShownCodeText : model.ShownMarkupText, isCode ? DesignerModel.CodeLineKey : (Func<string, string>)null)
			.Where(l => l.Change != LineChange.Same).Select(l => (l.Change == LineChange.Added ? "+" : "-") + l.Text.Trim()).ToArray();

		private async Task SetCaptionAsync(string text) => Assert.That(await model.EditAsync(e => {
			e.SetProperty("label1", "LabelProp", text);
			return null;
		}), model.Error);

		private static string[] MarkupOf(string before, string after) => new[] { $"-<property name=\"LabelProp\">{before}</property>", $"+<property name=\"LabelProp\">{after}</property>" };
		private static string[] CodeOf(string before, string after) => new[] { $"-this.label1.LabelProp = \"{before}\";", $"+this.label1.LabelProp = \"{after}\";" };

		[Test]
		public async Task UnsavedAndSavedChangesAreShownApart()
		{
			await CommitGeneratedCodeAsync();
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			void Check(bool commit, string[] markup, string[] code)
			{
				model.SetCompareWithCommit(commit);
				Assert.That(MarkedChanges(false), Is.EqualTo(markup));
				Assert.That(MarkedChanges(true), Is.EqualTo(code));
			}
			var nothing = new string[0];
			Check(false, nothing, nothing);
			Check(true, nothing, nothing);

			await SetCaptionAsync("Changed text");
			Check(false, MarkupOf("Third", "Changed text"), CodeOf("Third", "Changed text"));
			Check(true, nothing, nothing);
			Assert.That(model.ShownMarkupText + model.ShownCodeText, Does.Not.Contain("Changed text"), "the text is that of the files");

			Assert.That(await model.SaveAsync(), model.Error);
			Check(false, nothing, nothing);
			Check(true, MarkupOf("Third", "Changed text"), CodeOf("Third", "Changed text"));

			await SetCaptionAsync("Unsaved");
			Check(false, MarkupOf("Changed text", "Unsaved"), CodeOf("Changed text", "Unsaved"));
			Check(true, MarkupOf("Third", "Changed text"), CodeOf("Third", "Changed text"));

			Git(temp.Root, "commit -q -a -m Next");
			await model.PollAsync();
			Check(true, nothing, nothing);
			Check(false, MarkupOf("Changed text", "Unsaved"), CodeOf("Changed text", "Unsaved"));
		}

		[Test]
		public async Task CodeFileThatDiffersOnDiskIsNotAnUnsavedChange()
		{
			await CommitGeneratedCodeAsync();
			string file = AppCode("App.Third"), code = File.ReadAllText(file);
			// The same code written by another tool
			File.WriteAllText(file, code.Replace("if ((", "if((").Replace("\t\t\t// Container child", "\t\t\t// The child"));
			Assert.That(File.ReadAllText(file), Is.Not.EqualTo(code));
			Git(temp.Root, "commit -q -a -m Format");
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			foreach(bool commit in new[] { false, true }) {
				model.SetCompareWithCommit(commit);
				Assert.That(MarkedChanges(true), Is.Empty, "nothing has been changed");
			}

			// Outdated code
			File.WriteAllText(file, File.ReadAllText(file).Replace("\"Third\"", "\"Old\""));
			await model.PollAsync();
			Assert.That(MarkedChanges(true), Is.EqualTo(CodeOf("Third", "Old")), "the file on disk has changed");
			model.SetCompareWithCommit(false);
			Assert.That(MarkedChanges(true), Is.Empty, "the user has not edited the view");
			Assert.That(model.CanUpdateCurrent);
			model.ConfirmReplacing = update => true;
			await SetCaptionAsync("Unsaved");
			Assert.That(MarkedChanges(true), Is.EqualTo(CodeOf("Third", "Unsaved")), "only the edit");
			Git(temp.Root, "commit -q -a -m Old");
			await model.PollAsync();
			model.SetCompareWithCommit(true);
			Assert.That(MarkedChanges(true), Is.Empty, "the edit is not saved");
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

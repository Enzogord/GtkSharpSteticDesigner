using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>One view is saved alone, or all together.</summary>
	public partial class SolutionTests
	{
		private async Task ChangeAsync(string view, string label, string text)
		{
			await model.ShowAsync(view);
			Assert.That(await model.EditAsync(e => {
				e.SetProperty(label, "LabelProp", text);
				return null;
			}), model.Error);
		}

		[Test]
		public async Task OneViewIsSavedWithoutTheOthers()
		{
			await CommitGeneratedCodeAsync();
			await model.OpenAsync(Solution);
			string shared = Path.Combine(Path.GetDirectoryName(AppStetic), "generated.cs"), lib = File.ReadAllText(LibStetic), other = File.ReadAllText(AppCode("App.Other"));
			// This text needs a helper class in the shared file
			await ChangeAsync("App.Other", "label1", "stock:gtk-add Menu");
			await ChangeAsync("Lib.Second", "label2", "Lib text");
			await ChangeAsync("App.Third", "label1", "Long\ntext\nof three lines");

			Assert.That(await model.SaveAsync(view: model.CurrentItem), model.Error);
			Assert.That(model.ModifiedViews, Is.EquivalentTo(new[] { "App.Other", "Lib.Second" }));
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("of three lines").And.Contain(">Other<").And.Not.Contain("stock:"));
			Assert.That(File.ReadAllText(AppCode("App.Third")), Does.Contain("of three lines"));
			Assert.That(File.ReadAllText(AppCode("App.Other")), Is.EqualTo(other));
			Assert.That(File.ReadAllText(shared), Does.Not.Contain("IconLoader"), "the shared file is that of the saved views");
			Assert.That(File.ReadAllText(LibStetic), Is.EqualTo(lib));
			Assert.That(model.UnsavedProjects, Does.Contain("App").And.Contain("Lib"));
			await model.PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty, "the designer knows its own file");

			await model.ShowAsync("App.Other");
			Assert.That(model.SavedMarkupText, Does.Contain(">Other<"));
			await model.UndoAsync();
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "Lib.Second" }), "the other view can still be undone");
			await model.RedoAsync();

			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(model.IsModified, Is.False);
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("of three lines").And.Contain("stock:gtk-add Menu"));
			Assert.That(File.ReadAllText(shared), Does.Contain("IconLoader"));
			Assert.That(File.ReadAllText(LibStetic), Does.Contain("Lib text"));
			await model.OpenAsync(Solution);
			Assert.That(model.MismatchSummary, Is.EqualTo("The code matches the markup in all views"));
		}

		[Test]
		public async Task ViewsWithoutChangesAreNotSaved()
		{
			await model.OpenAsync(Solution);
			await ChangeAsync("App.Third", "label1", "Mine");
			string before = File.ReadAllText(AppStetic);
			await model.ShowAsync("App.Other");
			Assert.That(await model.SaveAsync(view: model.CurrentItem));
			Assert.That(File.ReadAllText(AppStetic), Is.EqualTo(before));
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Third" }));
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void SaveWritesTheOpenViewAndSaveAllTheRest() => InWindow((window, opened) => {
			void Edit(string view, string text)
			{
				WindowPicture.Wait(opened.ShowAsync(view));
				WindowPicture.Wait(opened.EditAsync(e => {
					e.SetProperty("label1", "LabelProp", text);
					return null;
				}));
				Pause();
			}
			WindowPicture.Wait(window.OpenAsync(Solution));
			Edit("App.Other", "Other text");
			Edit("App.Third", "Third text");
			Assert.That(new[] { window.SaveButton.IsEnabled, window.SaveAllButton.IsEnabled }, Is.All.True);
			SavePicture(window, "save-buttons.png");
			Click(window.SaveButton);
			Pause(800);
			Assert.That(opened.ModifiedViews, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(new[] { window.SaveButton.IsEnabled, window.SaveAllButton.IsEnabled }, Is.EqualTo(new[] { false, true }), "the open view is saved");
			Assert.That(MainWindow.SaveAllCommand.InputGestures.OfType<KeyGesture>().Single().Modifiers, Is.EqualTo(ModifierKeys.Control | ModifierKeys.Shift));
			Click(window.SaveAllButton);
			Pause(800);
			Assert.That(opened.IsModified, Is.False);
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("Other text").And.Contain("Third text"));
			Assert.That(window.SaveAllButton.IsEnabled, Is.False);
		});
	}
}

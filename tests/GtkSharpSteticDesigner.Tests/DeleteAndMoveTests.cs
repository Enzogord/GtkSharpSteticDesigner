using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Deleting views and moving them to another namespace.</summary>
	public partial class SolutionTests
	{
		[Test]
		public async Task UsedViewIsNotDeleted()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			var before = AllContents();
			var deletion = await model.FindDeletionAsync(Item("Lib.Panel"));
			Assert.That(deletion.Usages, Has.Some.Contains("Users.cs"));
			Assert.That(await ErrorOfAsync(model.DeleteViewAsync(Item("Lib.Panel"), deletion)), Is.TypeOf<EditException>());
			Assert.That(AllContents(), Is.EqualTo(before));
		}

		[Test]
		public async Task UnusedViewIsDeletedEverywhere()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			var deletion = await model.FindDeletionAsync(Item("App.Other"));
			Assert.That(deletion.Usages, Is.Empty);
			await model.DeleteViewAsync(Item("App.Other"), deletion);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.ViewItems.Select(i => i.Id), Has.None.EqualTo("App.Other").And.Some.EqualTo("App.First"));
			Assert.That(File.Exists(InApp("Other.cs")), Is.False);
			Assert.That(File.Exists(InApp(@"gtk-gui\App.Other.cs")), Is.False);
			Assert.That(File.ReadAllText(AppProject), Does.Not.Contain("Other.cs").And.Contain("First.cs"));
			Assert.That(File.ReadAllText(AppStetic), Does.Not.Contain("\"App.Other\"").And.Contain("\"App.First\""));
		}

		[Test]
		public async Task ViewGoesToAnotherNamespace()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			// The other class of the namespace goes first, so that "using Lib" would be left without a namespace
			var second = model.NewRename(Item("Lib.Second"), "Second", "Controls");
			await model.RenameViewAsync(Item("Lib.Second"), second, await model.FindRenameAsync(second));
			var rename = model.NewRename(Item("Lib.Panel"), "Panel", "Controls");
			Assert.That(rename.FindProblem(Item("Lib.Panel").Project.Document), Is.Null);
			Assert.That(model.NewRename(Item("Lib.Panel"), "Other", "Controls").FindProblem(Item("Lib.Panel").Project.Document), Is.Not.Null);
			var changes = await model.FindRenameAsync(rename);
			Assert.That(changes.NewErrors, Is.Empty);
			await model.RenameViewAsync(Item("Lib.Panel"), rename, changes);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.ViewItems.Select(i => i.Id), Has.Some.EqualTo("Controls.Panel"));
			Assert.That(File.ReadAllText(InLib("Panel.cs")), Does.Contain("namespace Controls"));
			Assert.That(File.ReadAllText(InLib(@"gtk-gui\Controls.Panel.cs")), Does.Contain("namespace Controls").And.Contain("\"Controls.Panel\""));
			Assert.That(File.ReadAllText(InLib("Lib.csproj")), Does.Contain(@"gtk-gui\Controls.Panel.cs").And.Contain("\"Panel.cs\""));
			string users = File.ReadAllText(InApp("Users.cs"));
			Assert.That(users, Does.Contain("using Controls;").And.Contain("Controls.Panel panel = new Panel()").And.Contain("typeof(global::Controls.Panel)").And.Contain("class Panel { }").And.Not.Contain("using Lib;"));
		}
	}
}

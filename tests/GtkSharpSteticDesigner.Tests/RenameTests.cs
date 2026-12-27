using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>New names of views, elements and event handlers in the small solution with code written by hand.</summary>
	public partial class SolutionTests
	{
		private static string Renamer => Path.Combine(Paths.Repository, @"src\GtkSharpSteticDesigner.Rename\bin\Debug\net48\stetic-rename.exe");
		private string InLib(string file) => Path.Combine(temp.Root, @"Sub\Lib", file);
		private string InApp(string file) => Path.Combine(temp.Root, "App", file);

		private static string Sources(params string[] files) => string.Join("", files.Select(f => "\r\n    <Compile Include=\"" + f + "\" />"));

		private const string Users = @"using Lib;
namespace App.Stuff
{
	// Panel is mentioned here
	public class Users
	{
		private readonly Lib.Panel panel = new Panel();
		public string Panel => ""Panel"" + nameof(Lib.Panel);
		public System.Type Type => typeof(global::Lib.Panel);
#if NEVER
		private Panel old;
#endif
	}
	public class PanelHelper { public class Panel { } }
}
";

		/// <summary>Adds the code written by hand and the generated code to both projects.</summary>
		private void WriteCode()
		{
			Write(InLib("Panel.cs"), "namespace Lib\r\n{\r\n\tpublic partial class Panel : Gtk.Bin\r\n\t{\r\n\t\tpublic Panel() { this.Build(); }\r\n\t\tpublic Panel(string text) : this() { label1.LabelProp = text; }\r\n\t\t~Panel() { }\r\n\t}\r\n}\r\n");
			File.WriteAllText(InLib("Panel.Part.cs"), "namespace Lib\n{\n\t// \u0427\u0430\u0441\u0442\u044C\n\tpublic partial class Panel { public static Panel Create() => new Panel(\"a\"); }\n}\n", Encoding.GetEncoding(1251));
			Write(InLib("Second.cs"), "namespace Lib { public partial class Second : Gtk.Bin { public Second() { this.Build(); } } }");
			foreach(var name in new[] { "First", "Other" })
				Write(InApp(name + ".cs"), "namespace App { public partial class " + name + " : Gtk.Bin { public " + name + "() { this.Build(); } } }");
			// The class is not in a file with its name
			Write(InApp("Views.cs"), "namespace App\n{\n\tpublic partial class Third : Gtk.Bin\n\t{\n\t\tpublic Third() { this.Build(); label1.Name = nameof(label1); this.label1.Hide(); Set(\"label1\"); }\n\t\tvoid Set(string label2) { var label1 = label2; label1.ToString(); }\n\t\tprotected void OnShown(object sender, System.EventArgs e) { }\n\t}\n}\n");
			File.WriteAllText(InApp("Users.cs"), Users, new UTF8Encoding(true));
			Write(InLib("Lib.csproj"), Project("LibAssembly", Sources("Panel.cs", "Panel.Part.cs", "Second.cs", @"gtk-gui\generated.cs", @"gtk-gui\Lib.Panel.cs", @"gtk-gui\Lib.Second.cs") + "<!-- Panel.cs -->"));
			Write(AppProject, Project("App", "<ProjectReference Include=\"..\\Sub\\Lib\\Lib.csproj\" />" + Sources("First.cs", "Other.cs", "Views.cs", "Users.cs", @"gtk-gui\generated.cs", @"gtk-gui\App.First.cs", @"gtk-gui\App.Other.cs", @"gtk-gui\App.Third.cs")));
			foreach(var stetic in new[] { LibStetic, AppStetic })
				using(var project = SteticProject.Open(stetic, SteticSolution.Load(Solution)))
					foreach(var check in project.Document.Views.Select(project.Check).Concat(new[] { project.CheckShared() }))
						project.Write(check);
			model.Renamer = new CodeRenamer(Renamer);
		}

		private Dictionary<string, string> AllContents() => Directory.GetFiles(temp.Root, "*", SearchOption.AllDirectories).Where(f => !f.Contains(@"\bin\")).ToDictionary(f => f.Substring(temp.Root.Length + 1), f => Convert.ToBase64String(File.ReadAllBytes(f)));

		private ViewItem Item(string id) => model.ViewItems.Single(i => i.Id == id);

		/// <summary>Assert.ThrowsAsync inside an asynchronous test with a dispatcher ends the message loop of the test itself.</summary>
		private static async Task<Exception> ErrorOfAsync(Task task)
		{
			try {
				await task;
			} catch(Exception ex) {
				return ex;
			}
			throw new AssertionException("There is no error");
		}

		private async Task<ChangeSet> FindAsync(string id, string name)
		{
			var rename = model.NewRename(Item(id), name);
			Assert.That(rename.FindProblem(Item(id).Project.Document), Is.Null);
			return await model.FindRenameAsync(rename);
		}

		[Test]
		public async Task RenamedViewChangesEverywhere()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			await model.ShowAsync("Lib.Panel");
			var before = AllContents();
			var rename = model.NewRename(Item("Lib.Panel"), " Board ");
			var changes = await model.FindRenameAsync(rename);
			Assert.That(AllContents(), Is.EqualTo(before), "finding only reads");
			Assert.That(changes.NewErrors, Is.Empty);
			Assert.That(changes.Warnings, Has.Count.EqualTo(1).And.Some.Contains("submodule Sub"));
			Assert.That(changes.Files.Where(f => f.IsChanged).Select(f => Path.GetFileName(Path.GetDirectoryName(f.Path)) + "/" + Path.GetFileName(f.Path)), Is.EquivalentTo(new[] {
				"Lib/Panel.cs", "Lib/Panel.Part.cs", "Lib/Lib.csproj", "gtk-gui/Lib.Panel.cs", "gtk-gui/gui.stetic", "gtk-gui/gui.stetic", "gtk-gui/App.First.cs", "App/Users.cs" }));
			Assert.That(changes.Options.Select(o => o.Kind + " " + o.Line), Is.EquivalentTo(new[] { "Comment 4", "Text 8", "InactiveCode 11" }));
			changes.Options.Single(o => o.Kind == MentionKind.Comment).IsChosen = true;
			await model.RenameViewAsync(Item("Lib.Panel"), rename, changes);

			Assert.That(model.CurrentView, Is.EqualTo("Lib.Board"));
			Assert.That(model.Error, Is.Empty);
			Assert.That(File.Exists(InLib("Panel.cs")) || File.Exists(InLib("Panel.Part.cs")) || File.Exists(InLib(@"gtk-gui\Lib.Panel.cs")), Is.False);
			Assert.That(File.ReadAllText(InLib("Board.cs")), Does.Contain("class Board : Gtk.Bin").And.Contain("public Board() {").And.Contain("public Board(string text)").And.Contain("~Board()").And.Not.Contain("Panel"));
			Assert.That(File.ReadAllText(InLib("Board.Part.cs"), Encoding.GetEncoding(1251)), Is.EqualTo("namespace Lib\n{\n\t// \u0427\u0430\u0441\u0442\u044C\n\tpublic partial class Board { public static Board Create() => new Board(\"a\"); }\n}\n"), "the encoding stays");
			Assert.That(File.ReadAllText(InLib(@"gtk-gui\Lib.Board.cs")), Does.Contain("this.Name = \"Lib.Board\"").And.Not.Contain("Panel"));
			Assert.That(File.ReadAllText(InLib("Lib.csproj")), Does.Contain("\"Board.cs\"").And.Contain("\"Board.Part.cs\"").And.Contain(@"gtk-gui\Lib.Board.cs").And.Contain("<!-- Panel.cs -->"));
			Assert.That(File.ReadAllText(LibStetic), Does.Contain("id=\"Lib.Board\"").And.Not.Contain("Lib.Panel"));
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("class=\"Lib.Board\" id=\"panel1\"").And.Not.Contain("Lib.Panel"));
			Assert.That(File.ReadAllText(InApp("Users.cs")), Is.EqualTo(Users.Replace("// Panel", "// Board").Replace("Lib.Panel panel = new Panel()", "Lib.Board panel = new Board()").Replace("nameof(Lib.Panel)", "nameof(Lib.Board)").Replace("::Lib.Panel", "::Lib.Board")), "other things with the same name stay");
			Assert.That(File.ReadAllBytes(InApp("Users.cs")).Take(3), Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));

			// The library still has the old class, but the designer goes on
			Assert.That(model.ViewItems.Where(i => i.IsMismatched).Select(i => i.Id), Is.Empty, "the code files match the markup");
			await model.ShowAsync("App.First");
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.Problems.Single(), Does.StartWith("Lib.Board is drawn from its current markup"));
			Assert.That(model.Picture, Is.Not.Null);
			await model.SelectAsync("panel1");
			Assert.That(await model.EditAsync(e => {
				e.SetProperty("panel1", "Caption", "text");
				return null;
			}), model.Error);
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(File.ReadAllText(AppCode("App.First")), Does.Contain("this.panel1 = new global::Lib.Board()").And.Contain("this.panel1.Caption = \"text\""));
			Assert.That(await model.OpenControlAsync());
			Assert.That(model.CurrentView, Is.EqualTo("Lib.Board"));

			// And back again
			var back = model.NewRename(Item("Lib.Board"), "Panel");
			await model.RenameViewAsync(Item("Lib.Board"), back, await model.FindRenameAsync(back));
			Assert.That(model.CurrentView, Is.EqualTo("Lib.Panel"));
			await model.ShowAsync("App.First");
			Assert.That(model.Error + string.Join(";", model.Problems), Is.Empty);
			var after = AllContents();
			foreach(var same in new[] { @"Sub\Lib\Panel.cs", @"Sub\Lib\Panel.Part.cs", @"Sub\Lib\Lib.csproj", @"Sub\Lib\gtk-gui\Lib.Panel.cs", @"Sub\Lib\gtk-gui\gui.stetic" })
				Assert.That(after[same], Is.EqualTo(before[same]), same);
		}

		[Test]
		public async Task RenameKeepsAFileWithAnotherNameAndAllowsAnotherCase()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			var rename = model.NewRename(Item("App.Third"), "Fourth");
			await model.RenameViewAsync(Item("App.Third"), rename, await model.FindRenameAsync(rename));
			Assert.That(File.ReadAllText(InApp("Views.cs")), Does.Contain("class Fourth").And.Contain("public Fourth()"));
			Assert.That(File.Exists(AppCode("App.Fourth")) && !File.Exists(AppCode("App.Third")));
			rename = model.NewRename(Item("App.Other"), "OTHER");
			Assert.That(rename.FindProblem(Item("App.Other").Project.Document), Is.Null);
			await model.RenameViewAsync(Item("App.Other"), rename, await model.FindRenameAsync(rename));
			Assert.That(Directory.GetFiles(InApp(""), "other.cs").Select(Path.GetFileName), Is.EqualTo(new[] { "OTHER.cs" }));
			Assert.That(File.ReadAllText(InApp("OTHER.cs")), Does.Contain("class OTHER"));
			Assert.That(File.ReadAllText(AppProject), Does.Contain("\"OTHER.cs\"").And.Contain(@"App.OTHER.cs").And.Contain(@"App.Fourth.cs"));
		}

		[Test]
		public async Task RenameIsRefusedBeforeAnythingIsWritten()
		{
			WriteCode();
			Write(InApp("Free.cs"), "namespace App { public partial class Taken { } public class Base : Second { } public class Second { } }");
			Write(InApp("Clash.cs"), "namespace App { using Lib; class Clash { Panel panel; } }");
			Write(AppProject, File.ReadAllText(AppProject).Replace("</ItemGroup></Project>", Sources("Free.cs") + "</ItemGroup></Project>"));
			await model.OpenAsync(Solution);
			string Problem(string id, string name) => model.NewRename(Item(id), name).FindProblem(Item(id).Project.Document);
			Assert.That(Problem("App.First", " "), Is.EqualTo("Enter the new name of the class"));
			Assert.That(Problem("App.First", "class"), Does.Contain("cannot be a name"));
			Assert.That(Problem("App.First", "My.Name"), Does.Contain("cannot be a name"));
			Assert.That(Problem("App.First", "First"), Is.EqualTo("Enter another name"));
			Assert.That(Problem("App.First", "OTHER"), Is.EqualTo("The project already has App.OTHER"));
			Write(AppCode("App.Old"), "");
			Assert.That(Problem("App.First", "Old"), Does.StartWith("The file already exists"));

			var before = AllContents();
			// Two partial classes would become one without an error of the compiler
			Assert.That((await ErrorOfAsync(FindAsync("App.First", "Taken"))).Message, Does.StartWith("There is already a class App.Taken in ").And.EndsWith("Free.cs"));
			Write(InApp("Fresh.cs"), "// another file");
			Assert.That((await ErrorOfAsync(FindAsync("App.First", "Fresh"))).Message, Does.StartWith("The file already exists"));
			File.Delete(InApp("Fresh.cs"));

			// A file changes after the list was shown
			var rename = model.NewRename(Item("App.First"), "Start");
			var changes = await model.FindRenameAsync(rename);
			File.AppendAllText(InApp("First.cs"), " ");
			Assert.That((await ErrorOfAsync(model.RenameViewAsync(Item("App.First"), rename, changes))).Message, Does.StartWith("The file has changed meanwhile"));
			Write(InApp("First.cs"), File.ReadAllText(InApp("First.cs")).TrimEnd());
			// The last file cannot be written, the others get back what they had
			changes = await model.FindRenameAsync(rename);
			using(new FileStream(AppStetic, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				var error = await ErrorOfAsync(model.RenameViewAsync(Item("App.First"), rename, changes));
				Assert.That(error is IOException || error is UnauthorizedAccessException, error.ToString());
			}
			Assert.That(AllContents(), Is.EqualTo(before));
			// The same list can be written when the file is free
			await model.RenameViewAsync(Item("App.First"), rename, changes);
			Assert.That(File.Exists(InApp("Start.cs")));
		}

		[Test]
		public async Task RenameAsksToSaveOnlyTheViewsItWrites()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			async Task Edit(string view, string id)
			{
				await model.ShowAsync(view);
				Assert.That(await model.EditAsync(e => {
					e.SetProperty(id, "WidthRequest", "50");
					return null;
				}), model.Error);
			}
			await Edit("App.Other", "label1");
			Assert.That(model.UnsavedForRename(Item("Lib.Panel")), Is.Empty);
			await Edit("App.First", "panel1");
			Assert.That(model.UnsavedForRename(Item("Lib.Panel")), Is.EqualTo(new[] { "App.First" }));
			var rename = model.NewRename(Item("Lib.Panel"), "Board");
			var changes = await model.FindRenameAsync(rename);
			Assert.That((await ErrorOfAsync(model.RenameViewAsync(Item("Lib.Panel"), rename, changes))).Message, Is.EqualTo("Save the changes first: App.First"));
			await model.ShowAsync("App.First");
			await model.UndoAsync();
			await model.RenameViewAsync(Item("Lib.Panel"), rename, changes);
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Other" }), "the other edit is still there and still not saved");
			Assert.That(File.ReadAllText(AppStetic), Does.Not.Contain("WidthRequest"));
		}

		[Test]
		public async Task RenameOfElementsReachesTheCodeWrittenByHand()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Task<bool> Edit(Action<ViewEditor> action) => model.EditAsync(e => {
				action(e);
				return null;
			});
			Assert.That(await Edit(e => e.SetSignal("label1", "Shown", "OnShown")), model.Error);
			Assert.That((await model.FindRenamedMembersAsync()).Count, Is.EqualTo(0), "a new handler is not a new name");
			Assert.That(await model.SaveAsync(), model.Error);
			string old = File.ReadAllText(InApp("Views.cs"));
			Assert.That(await Edit(e => e.Rename("label1", "middle")), model.Error);
			Assert.That(await Edit(e => e.Rename("middle", "caption")), model.Error);
			Assert.That(await Edit(e => e.SetSignal("caption", "Shown", "OnCaptionShown")), model.Error);
			var found = await model.FindRenamedMembersAsync();
			Assert.That(found.Single().Members.Select(m => m.Key + "=" + m.Value), Is.EquivalentTo(new[] { "label1=caption", "OnShown=OnCaptionShown" }));
			await model.FindChangesAsync(found);
			Assert.That(found[0].Problem, Is.Empty);
			Assert.That(found[0].Changes.NewErrors, Is.Empty);
			Assert.That(found[0].Changes.Files.Select(f => Path.GetFileName(f.Path)), Is.EqualTo(new[] { "Views.cs" }));
			Assert.That(found[0].Changes.Options.Select(o => o.Kind), Is.EqualTo(new[] { MentionKind.Text }));

			// The generated code cannot be written, so the code of the user stays too
			using(new FileStream(AppStetic, FileMode.Open, FileAccess.Read, FileShare.Read))
				Assert.That(await model.SaveAsync(found), Is.False);
			Assert.That(File.ReadAllText(InApp("Views.cs")), Is.EqualTo(old));
			Assert.That(model.Error, Does.StartWith("Not saved"));

			Assert.That(await model.SaveAsync(found), model.Error);
			Assert.That(File.ReadAllText(InApp("Views.cs")), Is.EqualTo(old.Replace("label1.Name = nameof(label1); this.label1", "caption.Name = nameof(caption); this.caption").Replace("OnShown", "OnCaptionShown")), "a local variable with the same name stays");
			Assert.That(File.ReadAllText(AppCode("App.Third")), Does.Contain("caption").And.Contain("OnCaptionShown").And.Not.Contain("label1"));
			Assert.That(await model.FindRenamedMembersAsync(), Is.Empty);

			// Undo after saving is a rename in the other direction
			await model.UndoAsync();
			await model.UndoAsync();
			await model.UndoAsync();
			found = await model.FindRenamedMembersAsync();
			Assert.That(found.Single().Members.Select(m => m.Key + "=" + m.Value), Is.EquivalentTo(new[] { "caption=label1", "OnCaptionShown=OnShown" }));
			await model.FindChangesAsync(found);
			Assert.That(await model.SaveAsync(found), model.Error);
			Assert.That(File.ReadAllText(InApp("Views.cs")), Is.EqualTo(old));
		}

		[Test]
		public async Task RenameOfElementsCanBeRefusedOrStopped()
		{
			WriteCode();
			Write(InApp("Views.cs"), "namespace App { public partial class Third : Gtk.Bin { int taken; public Third() { this.Build(); label1.Hide(); taken = 1; } } }");
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			async Task<MemberChanges> RenameTo(string from, string to)
			{
				Assert.That(await model.EditAsync(e => {
					e.Rename(from, to);
					return null;
				}), model.Error);
				var found = await model.FindRenamedMembersAsync();
				await model.FindChangesAsync(found);
				return found.Single();
			}
			Assert.That((await RenameTo("label1", "taken")).Problem, Does.Contain("already has taken"));
			var changes = await RenameTo("taken", "caption");
			Assert.That(changes.Problem, Is.Empty);
			await RenameTo("caption", "another");
			Assert.That(await model.SaveAsync(new[] { changes }), Is.False);
			Assert.That(model.Error, Does.Contain("changed meanwhile"));
			// The user can also keep the code
			string code = File.ReadAllText(InApp("Views.cs"));
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(File.ReadAllText(InApp("Views.cs")), Is.EqualTo(code));
			Assert.That(File.ReadAllText(AppCode("App.Third")), Does.Contain("another"));
		}

		[Test]
		public async Task RenameByAnAgentChangesTheCodeToo()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			Assert.That(await model.EditAsync(e => {
				e.Rename("label1", "caption");
				return null;
			}), model.Error);
			model.AgentMaySave = true;
			model.AnswerAgent(true);
			Assert.That((await ErrorOfAsync(model.SaveForAgentAsync())).Message, Does.Contain("changes of the user"), "the edit was made by the user");
			await model.UndoAsync();
			var tools = new AgentTools(model);
			Dictionary<string, object> Args(params object[] items) => Enumerable.Range(0, items.Length / 2).ToDictionary(i => (string)items[i * 2], i => items[i * 2 + 1]);
			var edited = await tools.CallAsync("edit_view", Args("view", "App.Third", "task", "Names", "operations", new object[] { Args("op", "rename", "element", "label1", "new_name", "caption") }));
			Assert.That(edited.IsError, Is.False, edited.Text);
			var saved = await model.SaveForAgentAsync();
			Assert.That(saved, Is.EqualTo(new[] { "App.Third", "new names in " + InApp("Views.cs"), "the old name is still in a text or comment in " + InApp("Views.cs") + ", line 5" }));
			Assert.That(File.ReadAllText(InApp("Views.cs")), Does.Contain("this.caption.Hide()"));
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void RenameWindowShowsTheChangesAndWritesThem()
		{
			WriteCode();
			var window = new MainWindow(Paths.Renderer, new UserSettings(Path.Combine(temp.Root, "settings.xml"))) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				opened.Renamer = new CodeRenamer(Renamer);
				string Folder(string name) => Path.Combine(TestContext.CurrentContext.WorkDirectory, name);
				ViewItem View(string id) => opened.ViewItems.Single(i => i.Id == id);
				bool? Run(RenameDialog dialog, Action action)
				{
					dialog.WindowStartupLocation = WindowStartupLocation.Manual;
					dialog.Left = -20000;
					dialog.ShowActivated = false;
					bool? result = null;
					Exception error = null;
					dialog.Dispatcher.BeginInvoke(new Action(() => {
						try {
							action();
						} catch(Exception ex) {
							error = ex;
							dialog.Close();
						}
					}), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
					result = dialog.ShowDialog();
					if(error != null)
						throw new Exception("In the dialog: " + error.Message, error);
					return result;
				}
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.First"));
				window.ShowRename = dialog => Run(dialog, () => {
					Assert.That(dialog.NameBox.Text, Is.EqualTo("Panel"));
					Assert.That(dialog.FindButton.IsEnabled || dialog.OkButton.IsEnabled, Is.False);
					Assert.That(dialog.Message.IsVisible, Is.False);
					dialog.NameBox.Text = "Second";
					Assert.That(dialog.Message.Text, Is.EqualTo("The project already has Lib.Second"));
					dialog.NameBox.Text = "Board";
					Assert.That(dialog.Message.IsVisible, Is.False);
					WindowPicture.Wait(dialog.FindAsync());
					Assert.That(dialog.OkButton.IsEnabled, dialog.Message.Text);
					Assert.That(dialog.Rows.Count(r => r.IsOptional), Is.EqualTo(3));
					Assert.That(dialog.Rows[0].Title, Does.Contain("new name"));
					Assert.That(dialog.Details.Text, Does.Contain("Board"));
					WindowPicture.Wait(Task.Delay(200));
					WindowPicture.Save(dialog, Folder("rename.png"));
					dialog.NameBox.Text = "Boards";
					Assert.That(dialog.OkButton.IsEnabled || dialog.Rows.Count > 0, Is.False, "the list belongs to the previous name");
					WindowPicture.Wait(dialog.FindAsync());
					var write = dialog.RenameAsync();
					WindowPicture.Wait(write);
					Assert.That(write.Result, dialog.Message.Text);
				});
				WindowPicture.Wait(window.AskRenameAsync(View("Lib.Panel")));
				Assert.That(File.Exists(InLib("Boards.cs")));
				Assert.That(opened.CurrentView, Is.EqualTo("App.First"));
				Assert.That(opened.Error, Is.Empty);

				// New names of elements are shown on saving
				WindowPicture.Wait(opened.ShowAsync("App.Third"));
				void Rename(string from, string to) => WindowPicture.Wait(opened.EditAsync(e => {
					e.Rename(from, to);
					return null;
				}));
				Rename("label1", "caption");
				window.ShowRename = dialog => false;
				var save = window.SaveAsync();
				WindowPicture.Wait(save);
				Assert.That(save.Result, Is.False);
				Assert.That(opened.ModifiedViews, Is.Not.Empty);
				window.ShowRename = dialog => Run(dialog, () => {
					while(dialog.Waiting.IsVisible || !dialog.PlainButton.IsEnabled)
						WindowPicture.Wait(Task.Delay(50));
					Assert.That(dialog.Intro.Text, Does.Contain("label1 is now caption"));
					WindowPicture.Save(dialog, Folder("rename-elements.png"));
					dialog.OkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				});
				save = window.SaveAsync();
				WindowPicture.Wait(save);
				Assert.That(save.Result, opened.Error);
				Assert.That(File.ReadAllText(InApp("Views.cs")), Does.Contain("this.caption.Hide()"));
			} finally {
				window.Close();
				System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}
	}

	/// <summary>Parts of renaming that need no solution.</summary>
	public class RenameTextTests
	{
		[Test]
		public void ProjectItemsGetNewNames()
		{
			string text = "<Compile Include=\"Views\\Old.cs;Views/Old.Part.cs\" />\n<!-- <Compile Include=\"Views\\Old.cs\" /> -->\n<Compile Update='views\\old.cs'><DependentUpon>Old.cs</DependentUpon></Compile>\n<Compile Include=\"Views\\*.cs\" />\n<Compile Include=\"Other\\Old.cs\" />";
			var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [@"C:\P\Views\Old.cs"] = @"C:\P\Views\New.cs", [@"C:\P\Views\Old.Part.cs"] = @"C:\P\Views\New.Part.cs" };
			foreach(var edit in ProjectText.RenameItems(text, renamed, @"C:\P\").OrderByDescending(e => e.Start))
				text = text.Remove(edit.Start, edit.Old.Length).Insert(edit.Start, edit.New);
			Assert.That(text, Is.EqualTo("<Compile Include=\"Views\\New.cs;Views/New.Part.cs\" />\n<!-- <Compile Include=\"Views\\Old.cs\" /> -->\n<Compile Update='views\\New.cs'><DependentUpon>New.cs</DependentUpon></Compile>\n<Compile Include=\"Views\\*.cs\" />\n<Compile Include=\"Other\\Old.cs\" />"));
		}

		[Test]
		public void NamesAreFollowedThroughUndoAndSaving()
		{
			var document = SteticDocument.Parse(Encoding.UTF8.GetBytes("<stetic-interface><widget class=\"Gtk.Bin\" id=\"A.View\"><property name=\"MemberName\" /><child><widget class=\"Gtk.VBox\" id=\"box\"><property name=\"MemberName\" />"
				+ string.Join("", new[] { "a", "b" }.Select((id, i) => "<child><widget class=\"Gtk.Label\" id=\"" + id + "\"><property name=\"MemberName\" /></widget><packing><property name=\"Position\">" + i + "</property></packing></child>"))
				+ "</widget></child></widget></stetic-interface>"));
			var types = Fixture.Get("Sample").NewCatalog();
			var editor = new ViewEditor(document, document.FindView("A.View"), types, new Conventions(document, types));
			string Names() => string.Join(" ", editor.RenamedMembers.Select(m => m.Key + "=" + m.Value).OrderBy(n => n, StringComparer.Ordinal));
			editor.Rename("a", "x");
			editor.Rename("b", "a");
			editor.Rename("x", "b");
			Assert.That(Names(), Is.EqualTo("a=b b=a"));
			editor.Undo();
			Assert.That(Names(), Is.EqualTo("a=x b=a"));
			editor.Undo();
			editor.Undo();
			Assert.That(Names(), Is.Empty);
			editor.Redo();
			Assert.That(Names(), Is.EqualTo("a=x"));
			editor.Delete("x");
			Assert.That(Names(), Is.Empty, "a deleted element has no new name");
			editor.Undo();
			editor.Rename("x", "a");
			Assert.That(Names(), Is.Empty);
		}
	}
}

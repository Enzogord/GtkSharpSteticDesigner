using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.CSharp;
using NUnit.Framework;
using SteticDesigner.App;
using SteticDesigner.Core;

namespace SteticDesigner.Tests
{
	/// <summary>A small solution: the program uses a panel of a library, and the library is in a submodule.</summary>
	[Apartment(ApartmentState.STA)]
	public class SolutionTests
	{
		private TempProject temp;
		private DesignerModel model;
		private string[] classes = { "Panel", "Second" };

		private string Solution => Path.Combine(temp.Root, "All.sln");
		private string AppStetic => Path.Combine(temp.Root, @"App\gtk-gui\gui.stetic");
		private string LibStetic => Path.Combine(temp.Root, @"Sub\Lib\gtk-gui\gui.stetic");
		private string LibOutput(string configuration) => Path.Combine(temp.Root, @"Sub\Lib\bin", configuration, "LibAssembly.dll");

		private static string View(string id, string content) => "  <widget class=\"Gtk.Bin\" id=\"" + id + "\" design-size=\"200 100\">\n    <property name=\"MemberName\" />\n    <child>\n" + content + "\n    </child>\n  </widget>\n";
		private static string Label(string id, string text) => "      <widget class=\"Gtk.Label\" id=\"" + id + "\">\n        <property name=\"MemberName\" />\n        <property name=\"LabelProp\">" + text + "</property>\n      </widget>";
		private static string Stetic(string libraries, string views) =>
			"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <configuration>\n    <images-root-path>..</images-root-path>\n  </configuration>\n  <import>\n" + libraries + "  </import>\n" + views + "</stetic-interface>";

		private static void Write(string file, string text)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, text, new UTF8Encoding(false));
		}

		private static string Project(string assembly, string references) =>
			"<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><AssemblyName>" + assembly + "</AssemblyName><OutputPath>bin\\Debug</OutputPath></PropertyGroup><ItemGroup>"
			+ "<Reference Include=\"gtk-sharp, Version=2.12.0.0\" />" + references + "</ItemGroup></Project>";

		[SetUp]
		public void SetUp()
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
			classes = new[] { "Panel", "Second" };
			temp = new TempProject();
			Directory.CreateDirectory(Path.Combine(temp.Root, ".git"));
			Write(Path.Combine(temp.Root, @"Sub\.git"), "gitdir: ../.git/modules/Sub");
			// The program comes first in the file, but it depends on the library
			Write(Solution, "Microsoft Visual Studio Solution File, Format Version 12.00\r\n"
				+ "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"App\", \"App\\App.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\r\nEndProject\r\n"
				+ "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Lib\", \"Sub\\Lib\\Lib.csproj\", \"{22222222-2222-2222-2222-222222222222}\"\r\nEndProject\r\n"
				+ "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Plain\", \"Plain\\Plain.csproj\", \"{33333333-3333-3333-3333-333333333333}\"\r\nEndProject\r\n");
			Write(Path.Combine(temp.Root, @"Plain\Plain.csproj"), Project("Plain", ""));
			Write(Path.Combine(temp.Root, @"App\App.csproj"), Project("App", "<ProjectReference Include=\"..\\Sub\\Lib\\Lib.csproj\" />"));
			Write(Path.Combine(temp.Root, @"Sub\Lib\Lib.csproj"), Project("LibAssembly", ""));
			Write(LibStetic, Stetic("", View("Lib.Panel", Label("label1", "Built text")) + View("Lib.Second", Label("label2", "Second"))));
			// The path of the library in the list is outdated
			Write(AppStetic, Stetic("    <widget-library name=\"../../Old/LibAssembly.dll\" />\n",
				View("App.First", "      <widget class=\"Lib.Panel\" id=\"panel1\">\n        <property name=\"MemberName\" />\n      </widget>") + View("App.Other", Label("label1", "Other")) + View("App.Third", Label("label1", "Third"))));
			Build("Debug");
			model = NewModel();
		}

		[TearDown]
		public void TearDown()
		{
			model.Dispose();
			temp.Dispose();
		}

		private static DesignerModel NewModel() => new DesignerModel(new RenderClient(Paths.Renderer), (file, solution) => SteticProject.Open(file, solution).Catalog);

		private void Build(string configuration, string members = "public string Caption { get; set; } ")
		{
			string gtk = SteticProject.FindGtk(), output = LibOutput(configuration);
			Directory.CreateDirectory(Path.GetDirectoryName(output));
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).ToArray(), output) { CompilerOptions = "/platform:x86 /target:library" };
			parameters.EmbeddedResources.Add(LibStetic);
			string panel = "{ " + members + "Gtk.Widget child; public NAME() { Add(new Gtk.Label(\"Built text\")); ShowAll(); } "
				+ "protected override void OnAdded(Gtk.Widget w) { child = w; w.Parent = this; } protected override void OnSizeRequested(ref Gtk.Requisition r) { r = child.SizeRequest(); } protected override void OnSizeAllocated(Gdk.Rectangle a) { base.OnSizeAllocated(a); child.SizeAllocate(a); } }";
			string code = "namespace Lib { " + string.Join(" ", classes.Select(n => "public class " + n + " : Gtk.Bin " + panel.Replace("NAME", n))) + " }";
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromSource(parameters, code);
				Assert.That(result.Errors.Cast<CompilerError>().Where(e => !e.IsWarning), Is.Empty);
			}
		}

		[Test]
		public void ProjectsAreOrderedByDependencies()
		{
			var solution = SteticSolution.Load(Solution);
			Assert.That(solution.Projects.Select(p => p.Name), Is.EqualTo(new[] { "Lib", "App" }));
			Assert.That(solution.Projects.Select(p => p.Submodule), Is.EqualTo(new[] { "Sub", "" }));
		}

		[Test]
		public void LibraryIsTakenFromTheProjectThatBuildsIt()
		{
			var problems = new List<string>();
			List<string> Find() => SteticSolution.Load(Solution).FindLibraries(AppStetic, SteticDocument.Load(AppStetic), problems);
			Assert.That(Find(), Is.EqualTo(new[] { LibOutput("Debug") }), "the outdated path is not used");
			Build("Release");
			File.SetLastWriteTimeUtc(LibOutput("Release"), DateTime.UtcNow.AddMinutes(1));
			Assert.That(Find(), Is.EqualTo(new[] { LibOutput("Release") }), "the last build is used");
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace("    <widget-library name=\"../../Old/LibAssembly.dll\" />\n", ""));
			Assert.That(Find(), Is.EqualTo(new[] { LibOutput("Release") }), "a reference missing from the list is added");
			Assert.That(problems, Is.Empty);
			Directory.Delete(Path.Combine(temp.Root, @"Sub\Lib\bin"), true);
			Assert.That(Find(), Is.Empty);
			Assert.That(problems, Is.EqualTo(new[] { "The project is not built: Lib" }));
		}

		[Test]
		public void CommandChecksAllProjects()
		{
			var output = new StringWriter();
			int code = Cli.Program.Run(new[] { "check", Solution }, output, new StringWriter(), SteticProject.Open);
			Assert.That(code, Is.EqualTo(Cli.Program.HasDifferences), "the code files are missing");
			Assert.That(output.ToString(), Does.Match("(?s)== Lib.*Lib.Panel.*== App.*App.First").And.Not.Contain("errors: 1"));
		}

		[Test]
		public async Task EditInLibraryIsVisibleInProgramAndSavedTogether()
		{
			await model.OpenAsync(Solution);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.ViewItems.Select(i => i.Group.Name + ":" + i.Id), Is.EqualTo(new[] { "App:App.First", "App:App.Other", "App:App.Third", "Lib:Lib.Panel", "Lib:Lib.Second" }));
			await model.ShowAsync("App.First");
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.Problems, Is.Empty, "the library is up to date and used as it is");
			var before = model.Picture.Png;

			await model.SelectAsync("panel1");
			Assert.That(model.CanOpenControl);
			Assert.That(await model.OpenControlAsync());
			Assert.That(model.CurrentView, Is.EqualTo("Lib.Panel"));
			Assert.That(model.SteticFile, Is.EqualTo(LibStetic));
			await model.SelectAsync("label1");
			Assert.That(await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "A completely different text");
				return null;
			}), model.Error);
			Assert.That(model.UnsavedProjects, Is.EqualTo("Unsaved: Lib (1, submodule Sub)"));
			Assert.That(model.ViewItems.Where(i => i.IsModified).Select(i => i.Id), Is.EqualTo(new[] { "Lib.Panel" }));

			await model.GoBackAsync();
			Assert.That(new[] { model.CurrentView, model.Selected.Id }, Is.EqualTo(new[] { "App.First", "panel1" }));
			Assert.That(model.CanGoBack, Is.False);
			Assert.That(model.Picture.Png, Is.Not.EqualTo(before), "the edit is visible without a build");
			Assert.That(model.Problems.Single(), Does.StartWith("Lib.Panel is drawn from its current markup"));
			Assert.That(model.CanUndo, Is.False, "the history belongs to the other view");

			await model.ShowAsync("App.Other");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Changed too");
				return null;
			});
			Assert.That(model.UnsavedProjects, Is.EqualTo("Unsaved: Lib (1, submodule Sub), App (1)"));
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.UnsavedProjects, Is.Empty);
			Assert.That(File.ReadAllText(LibStetic), Does.Contain("A completely different text"));
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("Changed too"));
			string Files(string stetic) => string.Join(" ", Directory.GetFiles(Path.GetDirectoryName(stetic)).Select(Path.GetFileName));
			Assert.That(Files(LibStetic), Is.EqualTo("generated.cs gui.stetic Lib.Panel.cs"), "only the changed view is written");
			Assert.That(Files(AppStetic), Is.EqualTo("App.Other.cs generated.cs gui.stetic"));

			// The saved view still differs from the library until it is built
			await model.ShowAsync("App.First");
			Assert.That(model.Problems.Count, Is.EqualTo(1));
			Build("Debug");
			await model.ReloadLibrariesAsync();
			Assert.That(model.Problems, Is.Empty);
		}

		[Test]
		public async Task ErrorInOneProjectLeavesAllFilesUntouched()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("Lib.Panel");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Mine");
				return null;
			});
			await model.ShowAsync("App.Other");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Mine too");
				return null;
			});
			// Another program changes the same view of the program
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace(">Other<", ">Theirs<"));
			string lib = File.ReadAllText(LibStetic);
			Assert.That(await model.SaveAsync(), Is.False);
			Assert.That(model.Conflicts, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(File.ReadAllText(LibStetic), Is.EqualTo(lib));
			await model.ResolveConflictsAsync(true);
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("Mine too"));
			Assert.That(File.ReadAllText(LibStetic), Does.Contain("Mine"));
		}

		[Test]
		public async Task ChangesOnDiskInLibraryReachTheOpenView()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.First");
			var before = model.Picture.Png;
			File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Built text", "Edited in another program"));
			await model.ReloadAsync();
			Assert.That(model.CurrentView, Is.EqualTo("App.First"));
			Assert.That(model.Picture.Png, Is.Not.EqualTo(before));
		}

		[Test]
		public async Task FileOfOpenedSolutionSwitchesToItsView()
		{
			await model.OpenAsync(Solution);
			string file = Path.Combine(Path.GetDirectoryName(LibStetic), "Lib.Second.cs");
			Assert.That(model.IsOpened(file));
			await model.OpenAsync(file);
			Assert.That(new[] { model.CurrentView, model.OpenedFile }, Is.EqualTo(new[] { "Lib.Second", Solution }));
			model.Search = "second";
			Assert.That(model.Views, Is.EqualTo(new[] { "Lib.Second" }));
		}

		[Test]
		public async Task SharedFileIsNotTouchedByUnrelatedEdit()
		{
			string shared = Path.Combine(Path.GetDirectoryName(LibStetic), "generated.cs");
			File.WriteAllText(shared, "// Written by another version");
			await model.OpenAsync(Solution);
			await model.ShowAsync("Lib.Panel");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "New");
				return null;
			});
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(File.ReadAllText(shared), Is.EqualTo("// Written by another version"));
		}

		/// <summary>A change is handled when two checks in a row see the same files.</summary>
		private async Task PollAsync()
		{
			await model.PollAsync();
			await model.PollAsync();
		}

		private async Task OpenWithCaptionAsync()
		{
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace("id=\"panel1\">\n", "id=\"panel1\">\n        <property name=\"Caption\">Hello</property>\n"));
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.First");
			await model.RememberCodeAsync();
			await PollAsync();
			Assert.That(new[] { model.Error, model.ChangedOnDisk }, Is.All.Empty);
		}

		[Test]
		public async Task ChangedMarkupIsOfferedAndNotReloadedByItself()
		{
			await OpenWithCaptionAsync();
			await model.ShowAsync("App.Other");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Mine");
				return null;
			});
			File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Built text", "Theirs"));
			await model.PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty, "the file may still be being written");
			await model.PollAsync();
			Assert.That(model.ChangedOnDisk, Does.StartWith("Changed on disk by another program: gui.stetic of Lib."));
			model.IgnoreChangedFiles();
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty, "the same change is offered once");

			File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Theirs", "Theirs again"));
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Not.Empty);
			await model.ReloadChangedFilesAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty);
			Assert.That(model.IsModified, "the unsaved edit is kept");
			Assert.That(model.CurrentView, Is.EqualTo("App.Other"));
			await model.ShowAsync("Lib.Panel");
			Assert.That(model.Root.All().First(n => n.Id == "label1").Markup.OuterXml, Does.Contain("Theirs again"));
		}

		[Test]
		public async Task OwnSaveAndRewrittenFileAreNotOffered()
		{
			await OpenWithCaptionAsync();
			await model.EditAsync(e => {
				e.SetProperty("panel1", "Caption", "Mine");
				return null;
			});
			Assert.That(await model.SaveAsync(), model.Error);
			File.SetLastWriteTimeUtc(LibStetic, DateTime.UtcNow.AddMinutes(1));
			File.SetLastWriteTimeUtc(Solution, DateTime.UtcNow.AddMinutes(1));
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty);
			Assert.That(model.Impacts, Is.Empty);
		}

		[Test]
		public async Task ProjectAddedToTheSolutionAppearsAfterReload()
		{
			await OpenWithCaptionAsync();
			await model.ShowAsync("App.Other");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Mine");
				return null;
			});
			Write(Path.Combine(temp.Root, @"Plain\gtk-gui\gui.stetic"), Stetic("", View("Plain.New", Label("label1", "New"))));
			Write(Path.Combine(temp.Root, @"Plain\Plain.csproj"), Project("Plain", "<Compile Include=\"gtk-gui\\generated.cs\" />"));
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Does.Contain("All.sln or its projects"));
			await model.ReloadChangedFilesAsync();
			Assert.That(new[] { model.Error, model.ChangedOnDisk }, Is.All.Empty);
			Assert.That(model.Views, Does.Contain("Plain.New"));
			Assert.That(model.CurrentView, Is.EqualTo("App.Other"));
			Assert.That(model.UnsavedProjects, Is.EqualTo("Unsaved: App (1)"));
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Is.Empty);
		}

		[Test]
		public async Task ProjectWithUnsavedChangesIsNotDropped()
		{
			await OpenWithCaptionAsync();
			await model.ShowAsync("Lib.Panel");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Mine");
				return null;
			});
			File.WriteAllLines(Solution, File.ReadAllLines(Solution).Where(l => !l.Contains("Lib.csproj")));
			await PollAsync();
			await model.ReloadChangedFilesAsync();
			Assert.That(model.Error, Does.StartWith("The solution was not reloaded: it no longer has Lib"));
			Assert.That(model.UnsavedProjects, Does.Contain("Lib"));
		}

		[Test]
		public async Task RebuiltLibraryIsPickedUpAndAffectedCodeIsUpdated()
		{
			await OpenWithCaptionAsync();
			Assert.That(model.CanUndo, Is.False);
			Build("Debug", "public string Subtitle { get; set; } ");
			await PollAsync();
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.UpdatedLibraries, Is.EqualTo("LibAssembly"));
			Assert.That(model.Impacts.Select(i => i.Id + ": " + i.Text), Is.EqualTo(new[] { "App.First: no longer sets panel1.Caption" }));
			await model.SelectAsync("panel1");
			await model.EditAsync(e => {
				e.SetProperty("panel1", "Subtitle", "New");
				return null;
			});
			Assert.That(model.Error, Is.Empty, "the new property is known");
			Assert.That(model.Impacts.Single().CanUpdate, Is.False, "a view with unsaved edits is written when it is saved");
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(model.Impacts, Is.Empty);
			string file = Path.Combine(Path.GetDirectoryName(AppStetic), "App.First.cs");
			Assert.That(File.ReadAllText(file), Does.Contain("Subtitle").And.Not.Contain("Caption"));

			Build("Debug", "public string Subtitle { get; set; } public string Caption { get; set; } ");
			await PollAsync();
			Assert.That(model.Impacts.Select(i => i.Id + ": " + i.Text), Is.EqualTo(new[] { "App.First: differences in the code: 1" }));
			Assert.That(File.ReadAllText(file), Does.Not.Contain("Caption"), "nothing is written without a request");
			Assert.That(await model.UpdateImpactsAsync(), model.Error);
			Assert.That(File.ReadAllText(file), Does.Contain("Caption"));
			Assert.That(model.Impacts, Is.Empty);
		}

		[Test]
		public async Task BuildWithoutEffectOnTheCodeIsSilent()
		{
			await OpenWithCaptionAsync();
			Build("Debug", "public string Caption { get; set; } public int Unused { get; set; } ");
			await PollAsync();
			Assert.That(model.Impacts, Is.Empty);
			Assert.That(model.ChangedOnDisk, Is.Empty);
		}

		[Test]
		public async Task LibraryDeletedDuringBuildIsWaitedFor()
		{
			await OpenWithCaptionAsync();
			File.Delete(LibOutput("Debug"));
			await PollAsync();
			Assert.That(model.Impacts, Is.Empty);
			Assert.That(model.Error, Is.Empty);
			Build("Debug", "");
			await PollAsync();
			Assert.That(model.Impacts.Single().Text, Is.EqualTo("no longer sets panel1.Caption"));
			model.DismissImpacts();
			await PollAsync();
			Assert.That(model.Impacts, Is.Empty);
		}

		[Test]
		public async Task RemovedControlIsReported()
		{
			await OpenWithCaptionAsync();
			File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Lib.Panel", "Lib.Renamed"));
			string name = "Panel";
			classes = new[] { "Renamed", "Second" };
			Build("Debug");
			await PollAsync();
			Assert.That(model.Impacts.Single().Text, Does.Contain("Lib." + name).And.Contain("was not found"));
			Assert.That(model.Impacts.Single().CanUpdate, Is.False);
		}

		[Test]
		public async Task ChangeInSingleProjectIsOffered()
		{
			await model.OpenAsync(LibStetic);
			await PollAsync();
			File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Built text", "Theirs"));
			await PollAsync();
			Assert.That(model.ChangedOnDisk, Does.StartWith("Changed on disk by another program: gui.stetic of Lib."));
			await model.ReloadChangedFilesAsync();
			Assert.That(new[] { model.Error, model.ChangedOnDisk }, Is.All.Empty);
		}

		[Test]
		public void WindowOffersReloadAndCodeUpdate()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace("id=\"panel1\">\n", "id=\"panel1\">\n        <property name=\"Caption\">Hello</property>\n"));
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.First"));
				WindowPicture.Wait(opened.RememberCodeAsync());
				WindowPicture.Wait(Task.Delay(4500));
				Assert.That(new[] { window.ChangedBar.Visibility, window.ImpactBar.Visibility }, Is.All.EqualTo(Visibility.Collapsed));
				File.WriteAllText(LibStetic, File.ReadAllText(LibStetic).Replace("Second", "Second changed"));
				Build("Debug", "");
				// Two checks of the timer are needed
				var watch = Stopwatch.StartNew();
				while(watch.ElapsedMilliseconds < 12000 && (window.ChangedBar.Visibility != Visibility.Visible || window.ImpactBar.Visibility != Visibility.Visible))
					WindowPicture.Wait(Task.Delay(200));
				WindowPicture.Wait(Task.Delay(500));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "solution-changes.png"));
				Assert.That(new[] { window.ChangedBar.Visibility, window.ImpactBar.Visibility }, Is.All.EqualTo(Visibility.Visible));
				Assert.That(window.DetailGrid.Columns.Select(c => c.ActualWidth), Is.All.GreaterThan(100));
				Assert.That(window.ReloadButton.Content, Is.EqualTo("Reload solution"));
				Assert.That(window.UpdateCodeButton.Content, Is.EqualTo("Update the code (1)"));
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test]
		public void SolutionWithoutSteticIsReported()
		{
			string file = Path.Combine(temp.Root, "Empty.sln");
			File.WriteAllText(file, "");
			WindowPicture.Wait(model.OpenAsync(file));
			Assert.That(model.Error, Does.StartWith("The solution has no projects with gui.stetic"));
		}
	}
}

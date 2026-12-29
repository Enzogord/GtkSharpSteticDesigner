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
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>A small solution: the program uses a panel of a library, and the library is in a submodule.</summary>
	[Apartment(ApartmentState.STA)]
	public partial class SolutionTests
	{
		private TempProject temp;
		private DesignerModel model;
		private string[] classes = { "Panel", "Second" };

		private string Solution => Path.Combine(temp.Root, "All.sln");
		private string AppStetic => Path.Combine(temp.Root, @"App\gtk-gui\gui.stetic");
		private string AppProject => Path.Combine(temp.Root, @"App\App.csproj");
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

		/// <summary>A new view is built before its contents are saved, so that it can be put into another one.</summary>
		[Test]
		public async Task UnsavedEditsAreNotAMismatchAfterABuild()
		{
			await OpenWithCaptionAsync();
			model.AgentMaySave = true;
			await Ask("create_view", "project", "App", "kind", "widget", "name", "Fresh");
			await EditByAgent("App.Fresh", "Text", Op("add", "type", "Gtk.Label", "target", "App.Fresh"));
			string Mark(string id) => model.ViewItems.Single(i => i.Id == id).Mismatch;
			await model.RefreshMarksAsync();
			Assert.That(Mark("App.Fresh"), Is.Empty);
			Build("Debug", "public string Caption { get; set; } public string Subtitle { get; set; } ");
			await PollAsync();
			await model.RefreshMarksAsync();
			Assert.That(await Ask("get_properties", "view", "App.First", "element", "panel1", "all", true), Does.Contain("Subtitle"), "the new build is used");
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Fresh" }));
			Assert.That(Mark("App.Fresh"), Is.Empty, "the code file matches the saved markup");
			Assert.That(model.Impacts, Is.Empty);
			// A real difference is still found
			File.AppendAllText(Path.Combine(Path.GetDirectoryName(AppStetic), "App.Fresh.cs"), "// by hand\nclass Extra { }\n");
			await model.RefreshMarksAsync();
			Assert.That(Mark("App.Fresh"), Is.Not.Empty);
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(Mark("App.Fresh"), Is.Empty);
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

		/// <summary>The window shuts down the dispatcher of its thread, so the thread is not shared with other tests.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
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

		internal static IEnumerable<DependencyObject> AllVisuals(DependencyObject from) =>
			new[] { from }.Concat(Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(from)).SelectMany(i => AllVisuals(System.Windows.Media.VisualTreeHelper.GetChild(from, i))));

		[Test, RequiresThread(ApartmentState.STA)]
		public void StartPageOffersRecentProjects()
		{
			string file = Path.Combine(temp.Root, @"User\settings.xml"), missing = Path.Combine(temp.Root, @"Gone\gtk-gui\gui.stetic");
			new UserSettings(file).Remember(missing);
			MainWindow NewWindow()
			{
				var created = new MainWindow(Paths.Renderer, new UserSettings(file)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
				created.Show();
				created.UpdateLayout();
				return created;
			}
			bool ShowsStart(MainWindow w)
			{
				Assert.That(new[] { w.Workspace.IsVisible, w.Toolbar.IsVisible }, Is.All.EqualTo(!w.StartPage.IsVisible));
				return w.StartPage.IsVisible;
			}
			string Rows(MainWindow w) => string.Join(" ", w.RecentList.Items.Cast<RecentProject>().Select(p => p.Name));
			void Press(MainWindow w, string name)
			{
				var button = AllVisuals(w.RecentList).OfType<System.Windows.Controls.Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
				((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
				WindowPicture.Wait(Task.Delay(300));
			}
			void WaitFor(Func<bool> done)
			{
				for(var watch = Stopwatch.StartNew(); !done() && watch.ElapsedMilliseconds < 10000;)
					WindowPicture.Wait(Task.Delay(100));
				Assert.That(done());
			}
			MainWindow first = NewWindow(), second = null;
			try {
				Assert.That(ShowsStart(first));
				Press(first, "Gone");
				var opened = (DesignerModel)first.DataContext;
				WaitFor(() => opened.Error.Length > 0 && first.RecentPanel.IsVisible);
				Assert.That(ShowsStart(first), "a project that is gone leaves the list on the screen");

				WindowPicture.Wait(first.OpenAsync(Path.GetDirectoryName(Path.GetDirectoryName(AppStetic))));
				Assert.That(ShowsStart(first), Is.False);
				WindowPicture.Wait(first.OpenAsync(Solution));
				Assert.That(opened.Error, Is.Empty);

				second = NewWindow();
				Assert.That(ShowsStart(second));
				Assert.That(Rows(second), Is.EqualTo("All.sln App.csproj Gone"));
				WindowPicture.Save(second, Path.Combine(TestContext.CurrentContext.WorkDirectory, "start.png"));
				Press(second, "Remove Gone from the list");
				Assert.That(Rows(second), Is.EqualTo("All.sln App.csproj"));
				Press(second, "App.csproj");
				WaitFor(() => !ShowsStart(second));
				Assert.That(((DesignerModel)second.DataContext).OpenedFile, Is.EqualTo(AppProject));
				WaitFor(() => new UserSettings(file).RecentProjects[0].Name == "App.csproj");
				Assert.That(new UserSettings(file).RecentProjects.Select(p => p.Path), Is.EqualTo(new[] { AppProject, Solution }));
			} finally {
				first.Close();
				second?.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void OnlySolutionsAndProjectsAreOpened()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				string Open(string path)
				{
					WindowPicture.Wait(window.OpenAsync(path));
					return opened.Error.Length > 0 ? opened.Error : opened.OpenedFile;
				}
				Assert.That(MainWindow.OpenFilter, Does.Not.Contain("stetic").And.Not.Contain("*.cs;").And.Not.Contain("*.cs|"));
				Assert.That(Open(AppStetic), Is.EqualTo("Open the solution or the project instead of " + AppStetic));
				Assert.That(opened.OpenedFile, Is.Null);
				Assert.That(window.ErrorBar.IsVisible && window.StartPage.IsVisible);
				string plain = Path.Combine(temp.Root, @"Plain\Plain.csproj");
				int questions = 0;
				window.ConfirmNewMarkup = _ => {
					questions++;
					return false;
				};
				Assert.That(Open(plain), Does.StartWith("There are no Stetic views"));
				Assert.That(questions, Is.EqualTo(1), "a GTK# project without views is offered to get them");
				string nested = Path.Combine(temp.Root, @"App\Nested\Nested.csproj");
				Write(nested, "<Project />");
				Assert.That(Open(nested), Does.StartWith("The project has no Stetic views"));
				Assert.That(Open(AppProject), Is.EqualTo(AppProject));
				Assert.That(opened.IsSolution, Is.False);
				Assert.That(window.Title, Does.Contain("App.csproj").And.EndsWith("- GtkSharpSteticDesigner Beta"));
				Assert.That(Open(Solution), Is.EqualTo(Solution));
				Assert.That(Open(Path.GetDirectoryName(plain)), Does.StartWith("There are no Stetic views"));
				Assert.That(opened.OpenedFile, Is.EqualTo(Solution), "the solution stays open");
				Assert.That(Open(Path.Combine(temp.Root, "App")), Is.EqualTo(Solution), "the project is a part of the solution");

				// An IDE passes the file of a view, and its project is opened
				string source = Path.Combine(temp.Root, @"App\Other.cs");
				Write(source, "namespace App { public partial class Other { } }");
				Assert.That(Open(source), Is.EqualTo(Solution));
				Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));
				File.Delete(AppProject);
				Assert.That(Open(source), Does.StartWith("There is no project"));
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		/// <summary>Windows are shown only outside of the screen or minimized, so that they do not disturb the work on this computer.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void WindowOpensAsItWasClosed()
		{
			string file = Path.Combine(temp.Root, @"User\settings.xml");
			MainWindow NewWindow()
			{
				var created = new MainWindow(Paths.Renderer, new UserSettings(file)) { ShowActivated = false, ShowInTaskbar = false };
				created.RestorePlacement();
				return created;
			}
			void ShowAndClose(MainWindow w)
			{
				w.Show();
				WindowPicture.Wait(Task.Delay(200));
				w.Close();
			}
			try {
				var window = NewWindow();
				Assert.That(window.WindowState, Is.EqualTo(WindowState.Maximized), "the first start");
				window.WindowState = WindowState.Minimized;
				ShowAndClose(window);
				Assert.That(new UserSettings(file).IsMaximized, "a minimized window is opened as it was before");

				window = NewWindow();
				window.WindowState = WindowState.Normal;
				window.WindowStartupLocation = WindowStartupLocation.Manual;
				window.Left = -20000;
				window.Top = 10;
				window.Width = 1000;
				window.Height = 700;
				ShowAndClose(window);
				var saved = new UserSettings(file);
				Assert.That(saved.IsMaximized, Is.False);
				Assert.That(saved.WindowBounds, Is.EqualTo(new Rect(-20000, 10, 1000, 700)));

				window = NewWindow();
				Assert.That(window.WindowState, Is.EqualTo(WindowState.Normal));
				Assert.That(new[] { window.Width, window.Height }, Is.EqualTo(new[] { 1000.0, 700.0 }));
				Assert.That(window.Left, Is.NaN, "Windows chooses the place if the saved one is not on the screen");
				window.Close();

				saved.SetPlacement(false, new Rect(20, 30, 900, 600));
				window = NewWindow();
				Assert.That(new Rect(window.Left, window.Top, window.Width, window.Height), Is.EqualTo(new Rect(20, 30, 900, 600)));
				Assert.That(window.WindowStartupLocation, Is.EqualTo(WindowStartupLocation.Manual));
				window.Close();
				Assert.That(new UserSettings(file).WindowBounds, Is.EqualTo(new Rect(20, 30, 900, 600)));
			} finally {
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void WindowRemembersItsFlags()
		{
			string file = Path.Combine(temp.Root, @"User\settings.xml");
			MainWindow NewWindow()
			{
				var created = new MainWindow(Paths.Renderer, new UserSettings(file)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
				created.Show();
				WindowPicture.Wait(created.OpenAsync(AppProject));
				WindowPicture.Wait(Task.Delay(200));
				return created;
			}
			string State(MainWindow w)
			{
				var opened = (DesignerModel)w.DataContext;
				Assert.That(new[] { w.HiddenBox.IsChecked, w.AllPropertiesBox.IsChecked, w.EmptyBox.IsChecked }, Is.EqualTo(new bool?[] { opened.ShowHidden, opened.ShowAllProperties, opened.ShowEmpty }));
				var spaces = AllVisuals(w.ViewList).OfType<System.Windows.Controls.TextBlock>().Where(t => t.Name == "Namespace").Select(t => t.IsVisible).Distinct().ToList();
				Assert.That(spaces, Is.EqualTo(new[] { w.NamespaceBox.IsChecked == true }));
				return opened.ShowHidden + " " + opened.ShowAllProperties + " " + opened.ShowEmpty + " " + w.NamespaceBox.IsChecked;
			}
			void Click(MainWindow w, System.Windows.Controls.Primitives.ToggleButton box)
			{
				// Setting the value does not raise Click
				box.IsChecked = box.IsChecked != true;
				box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				WindowPicture.Wait(Task.Delay(200));
			}
			MainWindow first = NewWindow(), second = null, third = null;
			try {
				Assert.That(State(first), Is.EqualTo("False False True True"));
				Click(first, first.HiddenBox);
				Click(first, first.AllPropertiesBox);
				Click(first, first.EmptyBox);
				Click(first, first.NamespaceBox);
				Assert.That(State(first), Is.EqualTo("True True False False"));
				second = NewWindow();
				Assert.That(State(second), Is.EqualTo("True True False False"));
				WindowPicture.Save(second, Path.Combine(TestContext.CurrentContext.WorkDirectory, "no-namespaces.png"));
				Click(second, second.HiddenBox);
				third = NewWindow();
				Assert.That(State(third), Is.EqualTo("False True False False"));
			} finally {
				first.Close();
				second?.Close();
				third?.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void DialogCreatesAViewInTheProject()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				opened.ConfirmReplacing = update => true;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				WindowPicture.Wait(opened.EditAsync(e => { e.SetProperty("label1", "LabelProp", "Unsaved"); return null; }));
				string solution = File.ReadAllText(Solution);

				NewViewDialog NewDialog()
				{
					var created = new NewViewDialog(opened, opened.CurrentItem) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
					created.Show();
					WindowPicture.Wait(Task.Delay(200));
					return created;
				}
				var dialog = NewDialog();
				Assert.That(((KeyValuePair<string, string>)dialog.ProjectBox.SelectedItem).Key, Is.EqualTo("App"));
				Assert.That(new[] { dialog.SpaceBox.Text, dialog.Message.Text, dialog.CreateButton.IsEnabled + "" }, Is.EqualTo(new[] { "App", "", "False" }));
				dialog.NameBox.Text = "Other";
				Assert.That(dialog.Message.Text, Is.EqualTo("The project already has App.Other"));
				dialog.NameBox.Text = "Details";
				dialog.FolderBox.Text = @"Views\Main";
				Assert.That(dialog.SpaceBox.Text, Is.EqualTo("App.Views.Main"));
				dialog.SpaceBox.Text = "App.Views";
				dialog.FolderBox.Text = "Views";
				dialog.FolderBox.Text = @"Views\Main";
				Assert.That(dialog.SpaceBox.Text, Is.EqualTo("App.Views.Main"), "a namespace equal to the usual one follows the folder again");
				dialog.SpaceBox.Text = "App.Mine";
				dialog.FolderBox.Text = "Views";
				Assert.That(dialog.SpaceBox.Text, Is.EqualTo("App.Mine"));
				Assert.That(dialog.CreateButton.IsEnabled);
				WindowPicture.Wait(Task.Delay(300));
				WindowPicture.Save(dialog, Path.Combine(TestContext.CurrentContext.WorkDirectory, "new-view.png"));
				opened.Search = "other";
				var creating = dialog.CreateAsync();
				WindowPicture.Wait(creating);
				Assert.That(creating.Result, dialog.Message.Text);
				WindowPicture.Wait(Task.Delay(300));

				Assert.That(opened.Error, Is.Empty);
				Assert.That(opened.CurrentView, Is.EqualTo("App.Mine.Details"));
				Assert.That(opened.Views, Does.Contain("App.Mine.Details"));
				Assert.That(File.Exists(Path.Combine(temp.Root, @"App\Views\Details.cs")) && File.Exists(AppCode("App.Mine.Details")));
				Assert.That(opened.ModifiedViews, Is.EqualTo(new[] { "App.Other" }), "the unsaved edit is kept");
				Assert.That(File.ReadAllText(AppStetic), Does.Not.Contain("Unsaved"));
				Assert.That(opened.SavedCodeText, Is.EqualTo(opened.CodeText));
				Assert.That(opened.Root.All().Any(n => n.IsEmpty), "there is a place for the contents");
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "new-view-opened.png"));

				// The files written here are not somebody else's changes
				WindowPicture.Wait(Task.Delay(4500));
				Assert.That(new[] { window.ChangedBar.Visibility, window.ConflictBar.Visibility, window.ImpactBar.Visibility }, Is.All.EqualTo(Visibility.Collapsed));
				Assert.That(File.ReadAllText(Solution), Is.EqualTo(solution));

				foreach(var kind in new[] { 1, 2 }) {
					dialog = NewDialog();
					Assert.That(dialog.FolderBox.Text, Is.EqualTo("Views"), "the folder of the open view");
					dialog.KindBox.SelectedIndex = kind;
					dialog.NameBox.Text = "Kind" + kind;
					creating = dialog.CreateAsync();
					WindowPicture.Wait(creating);
					Assert.That(creating.Result, dialog.Message.Text);
					Assert.That(opened.Error + opened.Picture?.Error, Is.Empty);
					Assert.That(opened.Picture.Png, Is.Not.Empty);
					WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "new-view-" + kind + ".png"));
					if(kind == 1) {
						var buttons = opened.Picture.Elements.Single(e => e.Id == "dialog1_ActionArea");
						Assert.That(buttons.Y + buttons.Height, Is.EqualTo(opened.Picture.Height), "the buttons are at the bottom");
						Assert.That(buttons.Height, Is.LessThan(60));
					}
					string slot = opened.Root.All().First(n => n.IsEmpty).Id;
					WindowPicture.Wait(opened.EditAsync(e => e.Add("Gtk.Label", slot)));
					Assert.That(opened.Error, Is.Empty);
				}
				WindowPicture.Wait(opened.SaveAsync());
				Assert.That(opened.Error, Is.Empty);
				Assert.That(opened.IsModified, Is.False);
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void ButtonFindsTheOpenViewInTheList()
		{
			// Enough views for the list to scroll
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace("</stetic-interface>", string.Concat(Enumerable.Range(100, 200).Select(n => $"  <widget class=\"Gtk.Bin\" id=\"App.Many{n}\" design-size=\"100 100\">\n    <property name=\"MemberName\" />\n  </widget>\n")) + "</stetic-interface>"));
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				var list = window.ViewList;
				bool IsVisible()
				{
					if(!(list.ItemContainerGenerator.ContainerFromItem(opened.CurrentItem) is System.Windows.Controls.ListBoxItem row) || !row.IsVisible)
						return false;
					double top = row.TranslatePoint(new Point(), list).Y;
					return top >= 0 && top + row.ActualHeight <= list.ActualHeight;
				}
				void Locate()
				{
					((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(window.LocateButton)).Invoke();
					WindowPicture.Wait(Task.Delay(400));
					Assert.That(IsVisible(), "the row is on the screen");
					Assert.That(list.SelectedItems, Is.EqualTo(new[] { opened.CurrentItem }));
				}

				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(Task.Delay(300));
				if(opened.CurrentItem == null)
					Assert.That(window.LocateButton.IsEnabled, Is.False);
				WindowPicture.Wait(opened.ShowAsync("App.Many250"));
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(window.LocateButton.IsEnabled);

				// Scrolled away, with other rows selected too
				list.SelectedItems.Add(opened.ViewItems[0]);
				list.ScrollIntoView(opened.ViewItems[0]);
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(IsVisible(), Is.False);
				Locate();
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "locate.png"));

				// The group is collapsed
				opened.CurrentItem.Group.IsExpanded = false;
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(IsVisible(), Is.False);
				Locate();

				bool HasHint() => AllVisuals(window.ViewsPanel).OfType<System.Windows.Controls.TextBlock>().Any(t => t.Text == "Search" && t.IsVisible);
				Assert.That(HasHint());
				// A search and a filter that do not hide the view stay
				opened.Search = "many2";
				Locate();
				Assert.That(HasHint(), Is.False);
				Assert.That(opened.Search, Is.EqualTo("many2"));
				opened.Search = "first";
				opened.Filter = ViewMarks.Deleted;
				WindowPicture.Wait(Task.Delay(300));
				Locate();
				Assert.That(opened.Search + opened.Filter, Is.EqualTo("" + ViewMarks.None));
				Assert.That(window.SearchBox.Text, Is.Empty);
				Assert.That(opened.CurrentView, Is.EqualTo("App.Many250"));
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void MenuOfTheListBelongsToWhatIsUnderTheMouse()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				var list = window.ViewList;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("Lib.Second"));
				WindowPicture.Wait(opened.ShowAsync("App.First"));
				WindowPicture.Wait(Task.Delay(1500));
				UIElement Under(object data) => AllVisuals(list).OfType<System.Windows.Controls.TextBlock>().First(t => t.IsVisible && (data is string name ? (t.DataContext as System.Windows.Data.CollectionViewGroup)?.Name is PaletteGroup g && g.Name == name : t.DataContext == data));
				void Mouse(UIElement on, System.Windows.Input.MouseButton button, bool down)
				{
					foreach(var routed in down ? new[] { UIElement.PreviewMouseDownEvent, UIElement.MouseDownEvent } : new[] { UIElement.PreviewMouseUpEvent, UIElement.MouseUpEvent })
						on.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, button) { RoutedEvent = routed });
				}
				void RightClick(object data)
				{
					var on = Under(data);
					Mouse(on, System.Windows.Input.MouseButton.Right, true);
					Mouse(on, System.Windows.Input.MouseButton.Right, false);
					on.RaiseEvent((RoutedEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { on, true }, null));
					WindowPicture.Wait(Task.Delay(200));
				}
				ViewItem Item(string id) => opened.ViewItems.Single(i => i.Id == id);
				string Selected() => string.Join(" ", list.SelectedItems.Cast<ViewItem>().Select(i => i.Id).OrderBy(i => i));
				string Projects() => string.Join(" ", opened.ViewItems.Select(i => i.Group).Distinct().Where(g => g.IsSelected).Select(g => g.Name));
				string asked = null;
				window.ShowNewView = dialog => asked = ((KeyValuePair<string, string>)dialog.ProjectBox.SelectedItem).Key + ":" + dialog.FolderBox.Text + ":" + dialog.SpaceBox.Text;
				void NewView() => window.NewViewItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));

				RightClick(Item("Lib.Second"));
				Assert.That(Selected(), Is.EqualTo("Lib.Second"));
				Assert.That(opened.CurrentView, Is.EqualTo("App.First"), "the menu does not open the view");
				NewView();
				Assert.That(asked, Does.StartWith("Lib:"));

				Mouse(Under(Item("Lib.Second")), System.Windows.Input.MouseButton.Left, true);
				Mouse(Under(Item("Lib.Second")), System.Windows.Input.MouseButton.Left, false);
				WindowPicture.Wait(Task.Delay(700));
				Assert.That(opened.CurrentView, Is.EqualTo("App.First"), "a click only selects");
				DoubleClick(Under(Item("Lib.Second")));
				WindowPicture.Wait(Task.Delay(700));
				Assert.That(opened.CurrentView, Is.EqualTo("Lib.Second"));

				RightClick("App");
				Assert.That(Projects() + "|" + Selected(), Is.EqualTo("App|"));
				Assert.That(Item("App.First").Group.IsExpanded, "the menu does not collapse the project");
				Assert.That(window.OpenLocationItem.IsEnabled, Is.False);
				Assert.That(window.UpdateSelectedItem.Header, Is.EqualTo("Update the code (3)..."), "all outdated views of the project");
				NewView();
				Assert.That(asked, Is.EqualTo("App::App"));
				WindowPicture.Wait(Task.Delay(3000));
				Assert.That(Projects() + "|" + Selected(), Is.EqualTo("App|"), "the regular checks keep the selection");
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "project-selected.png"));

				// The name selects a project, the arrow opens and closes it
				var lib = Item("Lib.Second").Group;
				Assert.That(lib.IsExpanded);
				Mouse(Under("Lib"), System.Windows.Input.MouseButton.Left, true);
				Mouse(Under("Lib"), System.Windows.Input.MouseButton.Left, false);
				WindowPicture.Wait(Task.Delay(200));
				Assert.That(Projects() + "|" + Selected(), Is.EqualTo("Lib|"));
				Assert.That(lib.IsExpanded);
				var arrows = AllVisuals(list).OfType<System.Windows.Controls.Primitives.ToggleButton>().ToList();
				Assert.That(arrows.SelectMany(AllVisuals).OfType<System.Windows.Controls.TextBlock>(), Is.Empty, "the name is not a part of the arrow");
				RightClick("App");
				// The mouse over a row is the same for a project and a view
				var mouseOver = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
				string Colors(DependencyObject row) => AllVisuals(row).OfType<System.Windows.Controls.Border>().Select(b => b.Background + " " + b.BorderBrush).First();
				var project = AllVisuals(list).OfType<System.Windows.Controls.Border>().Single(b => b.Name == "Row" && ((System.Windows.Data.CollectionViewGroup)b.DataContext).Name == lib);
				var usual = (UIElement)list.ItemContainerGenerator.ContainerFromItem(Item("Lib.Panel"));
				Assert.That(Colors(project), Is.EqualTo("#00FFFFFF #00FFFFFF"));
				project.SetValue(mouseOver, true);
				usual.SetValue(mouseOver, true);
				Assert.That(Colors(project), Is.EqualTo(Colors(usual)).And.Not.EqualTo("#00FFFFFF #00FFFFFF"));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "project-hover.png"));
				project.ClearValue(mouseOver);
				usual.ClearValue(mouseOver);
				Assert.That(Colors(project), Is.EqualTo("#00FFFFFF #00FFFFFF"));
				var arrow = arrows.Single(a => ((System.Windows.Data.CollectionViewGroup)a.DataContext).Name == lib);
				Mouse(AllVisuals(arrow).OfType<System.Windows.Shapes.Path>().Single(), System.Windows.Input.MouseButton.Left, true);
				Assert.That(Projects(), Is.EqualTo("App"), "the arrow does not select");
				((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(arrow)).Toggle();
				Assert.That(lib.IsExpanded, Is.False);
				((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(arrow)).Toggle();
				Assert.That(lib.IsExpanded);
				Mouse(arrow, System.Windows.Input.MouseButton.Left, false);
				WindowPicture.Wait(Task.Delay(200));

				RightClick("Lib");
				Assert.That(Projects(), Is.EqualTo("Lib"));
				NewView();
				Assert.That(asked, Does.StartWith("Lib::"));

				RightClick(Item("App.Other"));
				Assert.That(Projects() + "|" + Selected(), Is.EqualTo("|App.Other"));
				Assert.That(window.OpenLocationItem.IsEnabled);

				// Several selected views stay selected when the menu is opened on one of them
				list.SelectedItems.Add(Item("App.Third"));
				RightClick(Item("App.Third"));
				Assert.That(Selected(), Is.EqualTo("App.Other App.Third"));
				Assert.That(window.UpdateSelectedItem.Header, Is.EqualTo("Update the code (2)..."));
				RightClick(Item("App.First"));
				Assert.That(Selected(), Is.EqualTo("App.First"));
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void MenuAddsButtonsToAToolbar()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				opened.ConfirmReplacing = update => true;
				var menu = (System.Windows.Controls.ContextMenu)window.FindResource("ElementMenu");
				string Shown()
				{
					menu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent));
					return string.Join(" ", menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(i => i.Tag is string tag && tag.StartsWith("bar") && i.Visibility == Visibility.Visible).Select(i => i.Header));
				}
				void Click(string header)
				{
					menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => (string)i.Header == header).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
					WindowPicture.Wait(Task.Delay(700));
				}
				void Set(string name, string value) => WindowPicture.Wait(opened.CommitAsync(opened.Details.Single(r => r.Name == name), value));

				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				WindowPicture.Wait(opened.SelectAsync("label1"));
				Assert.That(Shown(), Is.Empty);
				WindowPicture.Wait(opened.DeleteAsync());
				WindowPicture.Wait(opened.EditAsync(e => e.Add("Gtk.VBox", "App.Other")));
				WindowPicture.Wait(opened.EditAsync(e => e.Add("Gtk.Toolbar", "vbox1")));
				Assert.That(opened.Error, Is.Empty);
				Assert.That(opened.Selected.Id, Is.EqualTo("toolbar1"));
				Assert.That(Shown(), Is.EqualTo("Add button Add separator"));
				WindowPicture.Wait(Task.Delay(700));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "toolbar-empty.png"));
				Click("Add button");
				Set("Label", "Add");
				Set("StockId", "gtk-add");
				Click("Add separator");
				Assert.That(Shown(), Is.EqualTo("Add button Add separator"));
				Click("Add button");
				Set("Label", "Delete");
				Set("StockId", "gtk-delete");
				Assert.That(opened.Error, Is.Empty);
				Assert.That(opened.Root.All().First(n => n.Id == "toolbar1").Children.Select(c => c.Caption), Is.EqualTo(new[] { "addAction", "separator", "deleteAction" }));
				Assert.That(window.Selection.IsVisible && window.Selection.Width < 100, "only the button is outlined");
				WindowPicture.Wait(Task.Delay(300));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "toolbar-properties.png"));
				window.StructurePage.IsSelected = true;
				// The rows appear after the tab is drawn, which takes longer on a busy computer
				for(int i = 0; i < 100 && window.Tree.SelectedItem == null; i++)
					WindowPicture.Wait(Task.Delay(100));
				Assert.That((window.Tree.SelectedItem as ElementNode)?.Id, Is.EqualTo("toolbar1#2"));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "toolbar-structure.png"));

				// The icon of an action has no size
				var dialog = new IconDialog(opened, "gtk-delete", true) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
				dialog.Show();
				WindowPicture.Wait(dialog.LoadAsync());
				Assert.That(dialog.Value, Is.EqualTo("gtk-delete"));
				Assert.That(dialog.SizePanel.IsVisible || dialog.ProjectPage.IsVisible, Is.False);
				dialog.Close();
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void MenuRunsItsCommands()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				opened.ConfirmReplacing = update => true;
				System.Windows.Controls.MenuItem Item(string header) => window.MainMenu.Items.OfType<System.Windows.Controls.MenuItem>().SelectMany(m => m.Items.OfType<System.Windows.Controls.MenuItem>()).Single(i => (string)i.Header == header);
				void Click(string header)
				{
					((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(Item(header))).Invoke();
					WindowPicture.Wait(Task.Delay(700));
				}
				void Press(System.Windows.Controls.Button button)
				{
					((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
					WindowPicture.Wait(Task.Delay(700));
				}
				// The items of a closed menu are not updated, so their commands are asked
				string Enabled() => string.Join(" ", new[] { "_New view...", "_Open...", "_Save", "Save _all", "_Reload project", "E_xit", "_Undo", "_Redo" }.Where(h =>
					!(Item(h).Command is System.Windows.Input.RoutedCommand command) || command.CanExecute(null, Item(h).CommandTarget ?? window)));
				string Text() => opened.Details.Single(r => r.Name == "LabelProp").Value;

				Assert.That(window.MainMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header), Is.EqualTo(new[] { "_File", "_Edit", "_Tools", "_Help" }));
				Assert.That(Enabled(), Is.EqualTo("_Open... E_xit"));
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				WindowPicture.Wait(opened.SelectAsync("label1"));
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(Enabled(), Is.EqualTo("_New view... _Open... _Reload project E_xit"));
				Assert.That(window.SaveButton.IsEnabled, Is.False, "nothing to save");
				Assert.That(window.Toolbar.Children.OfType<System.Windows.Controls.Button>().Take(4), Is.EqualTo(new[] { window.SaveButton, window.SaveAllButton, window.UndoButton, window.RedoButton }));
				WindowPicture.Wait(opened.CommitAsync(opened.Details.Single(r => r.Name == "LabelProp"), "First"));
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(Enabled(), Is.EqualTo("_New view... _Open... _Save Save _all _Reload project E_xit _Undo"));

				// The text that is still being typed is applied first, and undo takes back exactly it
				var field = AllVisuals(window.DetailGrid).OfType<System.Windows.Controls.TextBox>().Single(b => b.DataContext is DetailRow row && row.Name == "LabelProp");
				System.Windows.Input.FocusManager.SetFocusedElement(window, field);
				field.Text = "Second";
				Click("_Undo");
				Assert.That(Text(), Is.EqualTo("First"));
				Click("_Redo");
				Assert.That(Text(), Is.EqualTo("Second"));
				Assert.That(new[] { window.UndoButton.IsEnabled, window.RedoButton.IsEnabled }, Is.EqualTo(new[] { true, false }));
				Press(window.UndoButton);
				Assert.That(Text(), Is.EqualTo("First"));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "toolbar.png"));
				Press(window.RedoButton);
				Assert.That(Text(), Is.EqualTo("Second"));
				window.CenterTabs.SelectedIndex = 2;
				System.Windows.Input.FocusManager.SetFocusedElement(window, window.CodeTab.Box.TextArea);
				Click("_Undo");
				Assert.That(Text(), Is.EqualTo("First"), "the menu also works from the text tabs");

				Click("_Save");
				Assert.That(opened.Error, Is.Empty);
				Assert.That(File.ReadAllText(AppStetic), Does.Contain(">First<"));
				File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace(">First<", ">Outside<"));
				Click("_Reload project");
				WindowPicture.Wait(Task.Delay(1500));
				Assert.That(opened.Root.All().Single(n => n.Id == "label1"), Is.Not.Null);
				WindowPicture.Wait(opened.SelectAsync("label1"));
				Assert.That(Text(), Is.EqualTo("Outside"));

				WindowPicture.Wait(opened.CommitAsync(opened.Details.Single(r => r.Name == "LabelProp"), "Third"));
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(window.SaveButton.IsEnabled);
				Press(window.SaveButton);
				WindowPicture.Wait(Task.Delay(500));
				Assert.That(opened.Error, Is.Empty);
				Assert.That(File.ReadAllText(AppStetic), Does.Contain(">Third<"));
				Assert.That(window.SaveButton.IsEnabled, Is.False);

				window.CenterTabs.SelectedIndex = 0;
				WindowPicture.Wait(Task.Delay(300));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "menu.png"));
				bool closed = false;
				window.Closed += (s, e) => closed = true;
				Click("E_xit");
				Assert.That(closed);
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		private static void Git(string folder, string arguments)
		{
			var info = new ProcessStartInfo("git", "-c user.name=Test -c user.email=test@example.com -c core.autocrlf=false -c core.fsmonitor=false " + arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
			using(var process = Process.Start(info)) {
				string output = process.StandardOutput.ReadToEndAsync().Result + process.StandardError.ReadToEnd();
				process.WaitForExit();
				Assert.That(process.ExitCode, Is.Zero, output);
			}
		}

		private string Marks() => string.Join("; ", model.ViewItems.Where(i => i.IsMarked).Select(i => i.Id + ": " + i.Git + (i.IsMismatched ? " " + i.Mismatch : "")));
		private string AppCode(string view) => Path.Combine(Path.GetDirectoryName(AppStetic), view + ".cs");

		/// <summary>Generates the code of all views and commits it to two real repositories, one inside the other.</summary>
		private async Task CommitGeneratedCodeAsync()
		{
			await OpenWithCaptionAsync();
			foreach(var item in new[] { SteticProject.Open(LibStetic, SteticSolution.Load(Solution)), SteticProject.Open(AppStetic, SteticSolution.Load(Solution)) })
				foreach(var check in item.Document.Views.Select(item.Check).Concat(new[] { item.CheckShared() }))
					item.Write(check);
			Directory.Delete(Path.Combine(temp.Root, ".git"));
			File.Delete(Path.Combine(temp.Root, @"Sub\.git"));
			foreach(var folder in new[] { Path.Combine(temp.Root, "Sub"), temp.Root }) {
				Git(folder, "init -q");
				File.WriteAllText(Path.Combine(folder, ".git", "info", "exclude"), folder == temp.Root ? "Sub/\nbin/\n" : "bin/\n");
				Git(folder, "add -A");
				Git(folder, "commit -q -m Start");
			}
			await model.RefreshMarksAsync();
			Assert.That(Marks(), Is.Empty);
			Assert.That(model.MismatchSummary, Is.EqualTo("The code matches the markup in all views"));
		}

		[Test]
		public async Task ViewsShowTheStateOfTheirCodeInGit()
		{
			await CommitGeneratedCodeAsync();
			Git(temp.Root, "config core.fsmonitor true");
			// A comment does not make the code different from the markup
			File.AppendAllText(AppCode("App.First"), "// comment\n");
			File.AppendAllText(Path.Combine(Path.GetDirectoryName(LibStetic), "Lib.Second.cs"), "// comment\n");
			File.Delete(AppCode("App.Other"));
			await model.PollAsync();
			Assert.That(Marks(), Is.EqualTo("App.First: Modified; App.Other: Deleted There is no code file; Lib.Second: Modified"));
			Assert.That(model.MismatchSummary, Is.EqualTo("The code differs from the markup: 1 view"));
			Git(temp.Root, "add -A");
			Git(temp.Root, "rm -q --cached -- App/gtk-gui/App.Third.cs");
			await model.PollAsync();
			Assert.That(Marks(), Is.EqualTo("App.First: Modified, Staged; App.Other: Deleted, Staged There is no code file; App.Third: Added, Deleted, Staged; Lib.Second: Modified"));
			Assert.That(model.ViewItems[0].Description, Is.EqualTo("App.First\nThe code file in git: modified, staged"));
			Git(temp.Root, "commit -q -m Next");
			Git(Path.Combine(temp.Root, "Sub"), "checkout -q -- .");
			await model.PollAsync();
			Assert.That(Marks(), Is.EqualTo("App.Other: None There is no code file; App.Third: Added"));
			Git(temp.Root, "add -A");
			await model.PollAsync();
			Assert.That(Marks(), Is.EqualTo("App.Other: None There is no code file; App.Third: Added, Staged"));
			Assert.That(() => Git(temp.Root, "fsmonitor--daemon status"), Throws.InstanceOf<AssertionException>(), "reading the state does not start background processes of git");
		}

		[Test]
		public async Task ViewsWithOutdatedCodeAreMarked()
		{
			await CommitGeneratedCodeAsync();
			File.WriteAllText(AppCode("App.Other"), File.ReadAllText(AppCode("App.Other")).Replace("\"Other\"", "\"By hand\""));
			await model.PollAsync();
			Assert.That(Marks(), Is.EqualTo("App.Other: Modified Differences between the code and the markup: 2"));
			await model.ShowAsync("App.Other");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "By hand");
				return null;
			});
			await model.RefreshMarksAsync();
			Assert.That(model.MismatchSummary, Does.EndWith(": 1 view"), "the saved markup is compared");
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(Marks(), Is.EqualTo("App.Other: Modified"));

			// The markup changes in another program without the code
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace(">Third<", ">Changed<"));
			await PollAsync();
			await model.ReloadChangedFilesAsync();
			await model.RefreshMarksAsync();
			Assert.That(Marks(), Does.Contain("App.Third: None Differences").And.Contain("App.Other: Modified;"));
			Assert.That(model.Impacts, Is.Empty, "this has nothing to do with the libraries");

			model.Search = "first";
			Assert.That(model.MismatchSummary, Does.EndWith(": 1 view"), "all views are counted and not only the found ones");
		}

		/// <summary>The window shuts down the dispatcher of its thread, so the thread is not shared with other tests.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void WindowShowsMarks()
		{
			WindowPicture.Wait(CommitGeneratedCodeAsync());
			Git(temp.Root, "rm -q --cached -- App/gtk-gui/App.Third.cs");
			Git(temp.Root, "commit -q -m Third");
			File.AppendAllText(AppCode("App.First"), "// comment\n");
			File.Delete(AppCode("App.Other"));
			Git(temp.Root, "add -- App/gtk-gui/App.First.cs");
			string code = Path.Combine(Path.GetDirectoryName(LibStetic), "Lib.Second.cs");
			File.WriteAllText(code, File.ReadAllText(code).Replace("\"Second\"", "\"By hand\""));
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("Lib.Second"));
				var watch = Stopwatch.StartNew();
				while(watch.ElapsedMilliseconds < 10000 && !(opened.HasMismatches && opened.ViewItems[0].IsMarked))
					WindowPicture.Wait(Task.Delay(100));
				WindowPicture.Wait(Task.Delay(400));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "solution-marks.png"));
				var row = window.ViewList.ItemContainerGenerator.ContainerFromItem(opened.CurrentItem);
				IEnumerable<DependencyObject> All(DependencyObject o) => new[] { o }.Concat(Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(o)).SelectMany(i => All(System.Windows.Media.VisualTreeHelper.GetChild(o, i))));
				Assert.That(All(row).OfType<System.Windows.Shapes.Path>().Where(p => p.IsVisible).Select(p => p.Name), Is.EqualTo(new[] { "Edited", "Mismatch" }));
				var name = All(row).OfType<System.Windows.Controls.TextBlock>().First(t => t.Name == "Id");
				Assert.That(name.FontWeight, Is.EqualTo(FontWeights.Bold));
				Assert.That(new System.Windows.Documents.TextRange(name.ContentStart, name.ContentEnd).Text, Is.EqualTo("Second"));
				var space = All(row).OfType<System.Windows.Controls.TextBlock>().First(t => t.Name == "Namespace");
				Assert.That(space.Text, Is.EqualTo("Lib"));
				Assert.That(space.FontSize, Is.LessThan(name.FontSize));
				Assert.That(space.TranslatePoint(new Point(), (UIElement)row).Y, Is.GreaterThan(name.TranslatePoint(new Point(), (UIElement)row).Y));

				window.CenterTabs.SelectedIndex = 2;
				WindowPicture.Wait(Task.Delay(400));
				Assert.That(window.MismatchStrip.IsVisible);
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "outdated-code.png"));
				window.SelectMismatchedItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
				Assert.That(window.ViewList.SelectedItems.Cast<ViewItem>().Select(i => i.Id), Is.EquivalentTo(new[] { "App.Other", "Lib.Second" }));
				Assert.That(opened.CurrentView, Is.EqualTo("Lib.Second"), "selecting several views does not open another one");

				// The file of the view under the mouse is shown although several views are selected
				var shown = new List<string>();
				window.StartExplorer = shown.Add;
				foreach(var item in opened.ViewItems.Where(i => window.ViewList.ItemContainerGenerator.ContainerFromItem(i) != null).ToList()) {
					var under = (UIElement)window.ViewList.ItemContainerGenerator.ContainerFromItem(item);
					var menu = (System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs),
						System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { under, true }, null);
					under.RaiseEvent(menu);
					Assert.That(window.OpenLocationItem.IsEnabled);
					window.OpenLocationItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
					Assert.That(shown.Last(), Is.EqualTo(File.Exists(item.CodeFile) ? "/select,\"" + item.CodeFile + "\"" : "\"" + Path.GetDirectoryName(item.CodeFile) + "\""));
					Assert.That(Path.GetFileName(item.CodeFile), Is.EqualTo(item.Id + ".cs"));
				}
				// The editor gets the hand written class, not the generated file
				var started = new List<string>();
				window.StartEditor = (program, arguments) => started.Add(program);
				string app = Path.Combine(temp.Root, @"App\App.csproj");
				File.WriteAllText(app, File.ReadAllText(app).Replace("</ItemGroup>", "<Compile Include=\"First.cs\" /><Compile Include=\"gtk-gui\\App.First.cs\" /></ItemGroup>"));
				File.WriteAllText(Path.Combine(temp.Root, @"App\First.cs"), "namespace App\r\n{\r\n\t// class First in a comment\r\n\tpublic partial class First : Gtk.Bin\r\n\t{\r\n\t}\r\n}\r\n");
				var view = opened.ViewItems.Single(i => i.Id == "App.First");
				var place = GtkSharpSteticDesigner.Core.EventHandlers.FindClass(view.Project.SteticFile, view.Id);
				Assert.That(place.Path, Does.EndWith("First.cs").And.Not.Contains("gtk-gui"));
				Assert.That(File.ReadAllLines(place.Path)[place.Line - 1], Does.Contain("partial class First"));
				var target = (UIElement)window.ViewList.ItemContainerGenerator.ContainerFromItem(view);
				target.RaiseEvent((System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs),
					System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { target, true }, null));
				Assert.That(window.OpenCodeItem.IsEnabled);
				window.OpenCodeItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
				var waiting = Stopwatch.StartNew();
				while(started.Count == 0 && waiting.ElapsedMilliseconds < 10000)
					WindowPicture.Wait(Task.Delay(100));
				Assert.That(started, Is.EqualTo(new[] { place.Path }), "without a chosen editor the file is opened by its program");

				Assert.That(shown.Any(s => s.StartsWith("/select,")) && shown.Any(s => s.StartsWith("\"")), "a view without a code file shows its folder: " + string.Join(" ", shown));

				window.MismatchFilter.IsChecked = true;
				window.MismatchFilter.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, window.MismatchFilter));
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(window.ViewList.Items.Cast<ViewItem>().Select(i => i.Id), Is.EqualTo(new[] { "App.Other", "Lib.Second" }));
				Assert.That(opened.CurrentView, Is.EqualTo("Lib.Second"));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "filter.png"));
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test]
		public async Task ViewsAreFilteredByMarksAndSearch()
		{
			await CommitGeneratedCodeAsync();
			File.AppendAllText(AppCode("App.First"), "// comment\n");
			File.Delete(AppCode("App.Other"));
			Git(temp.Root, "add -- App/gtk-gui/App.First.cs");
			string code = Path.Combine(Path.GetDirectoryName(LibStetic), "Lib.Second.cs");
			File.WriteAllText(code, File.ReadAllText(code).Replace("\"Second\"", "\"By hand\""));
			await model.PollAsync();
			Assert.That(model.MismatchCount, Is.EqualTo("(2)"));
			var library = model.ViewItems.Last().Group;
			library.IsExpanded = false;

			string Shown(ViewMarks filter, string search = "")
			{
				model.Filter = filter;
				model.Search = search;
				return string.Join(" ", model.Views);
			}
			Assert.That(Shown(ViewMarks.Modified), Is.EqualTo("App.First Lib.Second"));
			Assert.That(library.IsExpanded, "found views are visible at once");
			Assert.That(Shown(ViewMarks.Added), Is.Empty);
			Assert.That(Shown(ViewMarks.Deleted), Is.EqualTo("App.Other"));
			Assert.That(Shown(ViewMarks.Staged), Is.EqualTo("App.First"));
			Assert.That(Shown(ViewMarks.Mismatched), Is.EqualTo("App.Other Lib.Second"));
			Assert.That(Shown(ViewMarks.Deleted | ViewMarks.Staged), Is.EqualTo("App.First App.Other"), "buttons add up");
			Assert.That(Shown(ViewMarks.Mismatched, "lib"), Is.EqualTo("Lib.Second"), "the search narrows the filter");
			Assert.That(Shown(ViewMarks.Staged, "lib"), Is.Empty);
			Assert.That(model.MismatchCount, Is.EqualTo("(2)"), "the number does not depend on the filter");
			Assert.That(Shown(ViewMarks.None), Is.EqualTo("App.First App.Other App.Third Lib.Panel Lib.Second"));
			Assert.That(library.IsExpanded, Is.False);

			// An updated view leaves the list and stays open
			model.Filter = ViewMarks.Mismatched;
			await model.ShowAsync("Lib.Second");
			await model.UpdateCodeAsync(await model.PrepareUpdatesAsync(new[] { model.CurrentItem }));
			Assert.That(model.Views, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(new[] { model.CurrentView, model.MismatchCount }, Is.EqualTo(new[] { "Lib.Second", "(1)" }));
		}

		[Test]
		public async Task UnsavedViewsAreFiltered()
		{
			await CommitGeneratedCodeAsync();
			model.Filter = ViewMarks.Unsaved;
			Assert.That(model.Views, Is.Empty);
			async Task Edit(string view)
			{
				await model.ShowAsync(view);
				await model.EditAsync(e => {
					e.SetProperty("label1", "LabelProp", "Changed");
					return null;
				});
				Assert.That(model.Error, Is.Empty);
			}
			await Edit("App.Other");
			Assert.That(model.Views, Is.EqualTo(new[] { "App.Other" }), "the list follows the edits");
			Assert.That(model.ViewItems.Single().IsMarked, Is.False);
			await Edit("Lib.Panel");
			Assert.That(model.Views, Is.EqualTo(new[] { "App.Other", "Lib.Panel" }));
			await model.UndoAsync();
			Assert.That(model.Views, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(model.CurrentView, Is.EqualTo("Lib.Panel"), "a view that leaves the list stays open");
			await model.RedoAsync();
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(model.Views, Is.Empty);
			model.Filter = ViewMarks.None;
			Assert.That(model.Views.Count, Is.EqualTo(5));
		}

		/// <summary>The list of the window must not disturb the open view when it changes under the filter.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void UnsavedFilterWorksInTheWindow()
		{
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				var opened = (DesignerModel)window.DataContext;
				opened.ConfirmReplacing = update => true;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				void Edit(string text) => WindowPicture.Wait(opened.EditAsync(e => {
					e.SetProperty("label1", "LabelProp", text);
					return null;
				}));
				Edit("One");
				window.UnsavedFilter.IsChecked = true;
				window.UnsavedFilter.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, window.UnsavedFilter));
				WindowPicture.Wait(Task.Delay(500));
				string Listed() => string.Join(" ", window.ViewList.Items.Cast<ViewItem>());
				Assert.That(Listed(), Is.EqualTo("App.Other"));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "unsaved-filter.png"));
				WindowPicture.Wait(opened.UndoAsync());
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(Listed(), Is.Empty);
				Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));
				Edit("Two");
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(Listed(), Is.EqualTo("App.Other"));
				Assert.That((window.ViewList.SelectedItem as ViewItem)?.Id, Is.EqualTo("App.Other"));
				Assert.That(window.UnsavedFilter.IsChecked, Is.True);
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[Test]
		public async Task OutdatedCodeIsUpdatedWithoutTouchingTheMarkup()
		{
			await CommitGeneratedCodeAsync();
			string markup = File.ReadAllText(AppStetic), good = File.ReadAllText(AppCode("App.Other"));
			File.WriteAllText(AppCode("App.Other"), good.Replace("\"Other\"", "\"By hand\""));
			File.Delete(AppCode("App.Third"));
			await model.ShowAsync("App.Other");
			await model.PollAsync();
			Assert.That(model.CanUpdateCurrent);
			Assert.That(model.IsModified, Is.False);
			var updates = await model.PrepareUpdatesAsync(model.ViewItems);
			Assert.That(updates.Select(u => u.Id), Is.EqualTo(new[] { "App.Other", "App.Third" }));
			Assert.That(updates.SelectMany(u => u.Losses), Is.Empty);
			Assert.That(await model.UpdateCodeAsync(updates), model.Error);
			Assert.That(Marks(), Is.Empty);
			Assert.That(model.CanUpdateCurrent, Is.False);
			Assert.That(model.CodeStatus, Is.EqualTo("The code matches the markup"));
			Assert.That(File.ReadAllText(AppCode("App.Other")), Is.EqualTo(good));
			Assert.That(File.Exists(AppCode("App.Third")));
			Assert.That(File.ReadAllText(AppStetic), Is.EqualTo(markup));
		}

		[Test]
		public async Task LostHandlersAreReportedBeforeWriting()
		{
			await CommitGeneratedCodeAsync();
			string file = AppCode("App.Other"), code = File.ReadAllText(file);
			int end = code.LastIndexOf("this.Hide");
			if(end < 0)
				end = code.LastIndexOf(";") + 1;
			File.WriteAllText(file, code.Insert(end, "\n\t\t\tthis.label1.Shown += new global::System.EventHandler (this.OnLabelShown);\n\t\t\t").Replace("private global::Gtk.Label label1;", "private global::Gtk.Label label1;\n\t\tprivate global::Gtk.Button extra;"));
			await model.ShowAsync("App.Other");
			await model.PollAsync();
			var expected = new[] { "Element: extra (Gtk.Button) is not in the markup", "Event handler: label1.Shown no longer calls OnLabelShown" };
			Assert.That((await model.PrepareUpdatesAsync(new[] { model.CurrentItem })).Single().Losses, Is.EqualTo(expected));
			Assert.That(await model.FindLossesOnSaveAsync(), Is.Empty, "nothing is being saved");
			var prepared = await model.PrepareUpdatesAsync(new[] { model.CurrentItem });
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "New");
				return null;
			});
			Assert.That(model.CanUpdateCurrent, Is.False, "saving writes the code");
			Assert.That((await model.FindLossesOnSaveAsync()).Single().Losses, Is.EqualTo(expected));
			await model.UpdateCodeAsync(prepared);
			Assert.That(File.ReadAllText(file), Does.Contain("OnLabelShown"), "a view edited in the meantime is not written");
			await model.EditAsync(e => {
				e.SetSignal("label1", "Shown", "OnLabelShown");
				return null;
			});
			Assert.That((await model.FindLossesOnSaveAsync()).Single().Losses, Is.EqualTo(expected.Take(1)), "the handler is in the markup now");
		}

		[Test]
		public async Task FirstEditOfOutdatedViewIsConfirmed()
		{
			await CommitGeneratedCodeAsync();
			string file = AppCode("App.Other"), good = File.ReadAllText(file), outdated = good.Replace("private global::Gtk.Label label1;", "private global::Gtk.Label label1;\n\t\tprivate global::Gtk.Button extra;");
			Assert.That(outdated, Is.Not.EqualTo(good));
			File.WriteAllText(file, outdated);
			var asked = new List<CodeUpdate>();
			bool answer = false;
			Task<bool> nested = null;
			Task<bool> Set(string text) => model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", text);
				return null;
			});
			model.ConfirmReplacing = update => {
				Assert.That(model.IsModified, Is.False, "nothing is changed before the answer");
				nested = Set("Nested");
				asked.Add(update);
				return answer;
			};
			await model.ShowAsync("App.Other");
			string Markup() => model.CurrentItem.Project.Document.FindView("App.Other").Element.OuterXml;
			string before = Markup();

			Assert.That(await model.EditAsync(e => {
				e.Copy("label1");
				return null;
			}), "copying changes nothing");
			Assert.That(await model.EditAsync(e => {
				e.Rename("label1", "1 bad");
				return null;
			}), Is.False);
			Assert.That(asked, Is.Empty, "an impossible edit is not asked about");
			Assert.That(model.Error, Is.Not.Empty);

			Assert.That(await Set("New"), Is.False);
			Assert.That(await nested, Is.False, "one question at a time");
			Assert.That(asked.Single().Losses, Is.EqualTo(new[] { "Element: extra (Gtk.Button) is not in the markup" }));
			Assert.That(Markup(), Is.EqualTo(before));
			Assert.That(new[] { model.IsModified, model.CanUndo }, Has.All.False);

			answer = true;
			Assert.That(await Set("New"), model.Error);
			Assert.That(await Set("Newer"), model.Error);
			await model.UndoAsync();
			await model.UndoAsync();
			Assert.That(Markup(), Is.EqualTo(before));
			Assert.That(await model.RedoAsync(), model.Error);
			Assert.That(asked.Count, Is.EqualTo(2), "asked once more after the refusal, and then never again");
			Assert.That(await model.FindLossesOnSaveAsync(), Is.Empty, "already agreed");

			// Another change of the code file has not been agreed to
			File.WriteAllText(file, outdated.Replace("Gtk.Button extra", "Gtk.Entry extra"));
			Assert.That((await model.FindLossesOnSaveAsync()).Single().Losses.Count, Is.EqualTo(1));
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(File.ReadAllText(file), Does.Not.Contain("extra").And.Contain("\"New\""));
			Assert.That(await Set("Last"), model.Error);
			Assert.That(asked.Count, Is.EqualTo(2), "the code matches now");
			Assert.That(await model.SaveAsync(), model.Error);

			// The agreement ends with saving
			answer = false;
			File.WriteAllText(file, outdated);
			Assert.That(await model.UndoAsync(), Is.False);
			Assert.That(asked.Count, Is.EqualTo(3), "undo changes the view too");
			Assert.That(model.CanUndo);

			// Without a code file there is nothing to lose
			File.Delete(file);
			Assert.That(await Set("Free"), model.Error);
			Assert.That(asked.Count, Is.EqualTo(3));
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void WindowAsksBeforeFirstEditOfOutdatedView()
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
			WindowPicture.Wait(CommitGeneratedCodeAsync());
			string file = AppCode("App.Other");
			File.WriteAllText(file, File.ReadAllText(file).Replace("\"Other\"", "\"By hand\""));
			var window = new MainWindow(Paths.Renderer) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
			try {
				var opened = (DesignerModel)window.DataContext;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				WindowPicture.Wait(opened.SelectAsync("label1"));
				bool answer = false;
				int questions = 0, marked = 0;
				string details = "";
				timer.Tick += (s, e) => {
					var dialog = window.OwnedWindows.OfType<CodeUpdateDialog>().FirstOrDefault();
					if(dialog == null)
						return;
					questions++;
					marked = dialog.Marks.Drawn;
					details = dialog.Details.Text;
					if(!answer)
						WindowPicture.Save(dialog, Path.Combine(TestContext.CurrentContext.WorkDirectory, "edit-question.png"));
					dialog.DialogResult = answer;
				};
				timer.Start();
				void Type(string text)
				{
					opened.Details.Single(r => r.Name == "LabelProp").Value = text;
					WindowPicture.Wait(Task.Delay(700));
				}
				Type("Refused");
				Assert.That(questions, Is.EqualTo(1));
				Assert.That(details, Is.EqualTo("this.label1.LabelProp=\"By hand\"\nthis.label1.LabelProp=\"Other\""));
				Assert.That(marked, Is.EqualTo(2), "both lines are coloured");
				Assert.That(opened.IsModified, Is.False);
				Assert.That(opened.Details.Single(r => r.Name == "LabelProp").Value, Is.EqualTo("Other"));
				answer = true;
				Type("Agreed");
				Type("Again");
				Assert.That(questions, Is.EqualTo(2));
				Assert.That(opened.IsModified);
				Assert.That(opened.Details.Single(r => r.Name == "LabelProp").Value, Is.EqualTo("Again"));
			} finally {
				timer.Stop();
				WindowPicture.Wait(((DesignerModel)window.DataContext).SaveAsync());
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		[TestCase(" M a", "Modified")]
		[TestCase("M  a", "Modified, Staged")]
		[TestCase("MM a", "Modified, Staged")]
		[TestCase("A  a", "Added, Staged")]
		[TestCase("AM a", "Modified, Added, Staged")]
		[TestCase("?? a", "Added")]
		[TestCase(" D a", "Deleted")]
		[TestCase("D  a", "Deleted, Staged")]
		[TestCase("UU a", "Modified")]
		[TestCase("AA a", "Modified")]
		public void GitStatusIsParsed(string line, string state) => Assert.That(GitFiles.Parse(line + "\0").Single().Value.ToString(), Is.EqualTo(state));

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

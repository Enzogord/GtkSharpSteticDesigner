using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>The process of the designer itself: its window, the opened solutions and the connected agents.</summary>
	[Apartment(ApartmentState.STA)]
	public class WindowMemoryTests
	{
		private Samples samples;
		private Designer designer;

		private DesignerModel Model => designer.Model;
		private MainWindow Window => designer.Window;

		private void Start()
		{
			samples = new Samples();
			designer = new Designer(samples.Settings);
			designer.Open(samples.First);
			Designer.Wait(Model.RememberCodeAsync());
			designer.Show("App.First");
		}

		[TearDown]
		public void TearDown()
		{
			designer?.Dispose();
			designer = null;
			samples?.Dispose();
			samples = null;
		}

		private static int Alive(IEnumerable<WeakReference> references) => references.Count(r => r.IsAlive);

		/// <summary>Background work with the closed parts may still be going on.</summary>
		private static int AliveInTheEnd(IReadOnlyCollection<WeakReference> references, int expected)
		{
			for(int i = 0; i < 100; i++) {
				Designer.Pause(100);
				Designer.Idle();
				Sample.Collect();
				if(Alive(references) <= expected)
					break;
			}
			return Alive(references);
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B1ViewsAndTabs()
		{
			Measurement.OnlyFull();
			Start();
			var measured = Measurement.Run("B1 views and tabs", 500, i => {
				designer.Show(Samples.Views[i % Samples.Views.Length]);
				for(int tab = 0; tab < 3; tab++) {
					Window.CenterTabs.SelectedIndex = (i + tab) % 3;
					Designer.Idle();
				}
				Window.RightTabs.SelectedIndex = i % 3;
				Designer.Idle();
			}, settle: Designer.Idle);
			measured.AssertManaged(5);
			measured.AssertMemory(30);
			measured.AssertObjects();
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B2EditsAndSaving()
		{
			Measurement.OnlyFull();
			Start();
			designer.Show("App.Large");
			var measured = Measurement.Run("B2 edit, undo, redo, save", 1000, i => {
				designer.Edit(e => e.SetProperty("label1", "LabelProp", "Text " + i));
				designer.Edit(e => e.Undo());
				designer.Edit(e => e.Redo());
				var saving = Model.SaveAsync();
				Designer.Wait(saving);
				Assert.That(saving.Result, Model.Error);
			}, settle: Designer.Idle);
			// Every step of undo keeps the markup, up to the limit of the history
			double step = Model.Root.Markup.OuterXml.Length * 2 / 1024.0;
			TestContext.WriteLine("A step of undo takes " + step + " KB");
			measured.AssertManaged(step * 1.5);
			measured.AssertObjects();
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B2HistoryLimit()
		{
			Measurement.OnlyFull();
			Start();
			designer.Show("App.Large");
			designer.Edit(e => e.HistoryLimit = 1024 * 1024);
			var measured = Measurement.Run("B2 edits beyond the limit of the history", 1000, i => designer.Edit(e => e.SetProperty("label1", "LabelProp", "Text " + i)), warmUp: 200, settle: Designer.Idle);
			measured.AssertManaged(3);
			measured.AssertObjects();
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B2OneTaskOfAnAgent()
		{
			Measurement.OnlyFull();
			Start();
			var tools = new AgentTools(Model);
			var measured = Measurement.Run("B2 small edits in one task of an agent", 1000, i => Call(tools, "edit_view", Edit("App.Large", "One task", "New text " + i)), settle: Designer.Idle);
			measured.AssertManaged(3);
			measured.AssertObjects();
		}

		private static void Call(AgentTools tools, string tool, Dictionary<string, object> arguments)
		{
			var calling = tools.CallAsync(tool, arguments);
			Designer.Wait(calling);
			Assert.That(calling.Result.IsError, Is.False, calling.Result.Text);
		}

		private static Dictionary<string, object> Edit(string view, string task, string text) => new Dictionary<string, object> {
			["view"] = view, ["task"] = task,
			["operations"] = new object[] { new Dictionary<string, object> { ["op"] = "set", ["element"] = "label1", ["name"] = "LabelProp", ["value"] = text } }
		};

		/// <summary>The handler that remembers what the menu of the list was opened for. The menu itself would appear on the screen.</summary>
		private void OpenContextMenu()
		{
			var row = Window.ViewList.ItemContainerGenerator.ContainerFromItem(Model.CurrentItem) ?? (DependencyObject)Window.ViewList;
			var arguments = (ContextMenuEventArgs)typeof(ContextMenuEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 2).Invoke(new object[] { row, true });
			typeof(MainWindow).GetMethod("OnViewMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Window, new object[] { Window.ViewList, arguments });
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private void UseBothSolutions(List<WeakReference> closed)
		{
			designer.Show("App.Large");
			designer.Edit(e => e.SetProperty("label1", "LabelProp", "Changed"));
			designer.Edit(e => e.Undo());
			OpenContextMenu();
			closed.AddRange(designer.PartsOfSolution());
			designer.Open(samples.Second);
			designer.Show("Alone.View");
			OpenContextMenu();
			closed.AddRange(designer.PartsOfSolution());
			designer.Open(samples.First);
			designer.Show("App.First");
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B3Solutions()
		{
			Start();
			var closed = new List<WeakReference>();
			var measured = Measurement.Run("B3 two solutions in turns", Measurement.Repeats(10, 30), i => UseBothSolutions(closed), warmUp: Measurement.Repeats(5, 10), step: 2, settle: Designer.Idle);
			Assert.That(closed.Count, Is.GreaterThan(100));
			Assert.That(AliveInTheEnd(closed, 0), Is.Zero, "parts of closed solutions");
			measured.AssertManaged(Measurement.IsFull ? 60 : 200);
			measured.AssertObjects();
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B3RebuiltLibrary()
		{
			Measurement.OnlyFull();
			Start();
			var replaced = new List<WeakReference>();
			var measured = Measurement.Run("B3 refresh and a rebuilt library", 30, i => {
				Remember(replaced);
				samples.BuildLibrary(i);
				Designer.Wait(Model.ReloadLibrariesAsync());
				Assert.That(Model.Error, Is.Empty);
				Remember(replaced);
				Designer.Wait(Model.ReloadLibrariesAsync());
			}, warmUp: 10, step: 2, settle: Designer.Idle);
			Assert.That(AliveInTheEnd(replaced, 0), Is.Zero, "catalogs of the previous builds");
			measured.AssertManaged(60);
			measured.AssertObjects();
		}

		/// <summary>Only the current project uses the libraries here.</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		private void Remember(List<WeakReference> references) => references.AddRange(Model.Projects.Where(p => p.Ready != null).SelectMany(p => new object[] { p.Ready, p.Ready.Catalog }).Select(o => new WeakReference(o)));

		private static readonly JavaScriptSerializer json = new JavaScriptSerializer();

		private async Task WorkAsAgentAsync(string pipe, int number)
		{
			using(var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous)) {
				await Task.Run(() => stream.Connect(10000));
				var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
				var reader = new StreamReader(stream, new UTF8Encoding(false));
				async Task Ask(string tool, Dictionary<string, object> arguments)
				{
					await writer.WriteLineAsync(json.Serialize(new Dictionary<string, object> { ["agent"] = "agent " + number, ["tool"] = tool, ["arguments"] = arguments }));
					var answer = (IDictionary<string, object>)json.DeserializeObject(await reader.ReadLineAsync());
					Assert.That(answer["error"], Is.False, (string)answer["text"]);
				}
				await Ask("get_status", new Dictionary<string, object>());
				await Ask("edit_view", Edit("App.Large", "Task " + number, "New text " + number));
				await Ask("get_picture", new Dictionary<string, object> { ["view"] = "App.Large" });
				await Ask("undo_task", new Dictionary<string, object> { ["view"] = "App.Large" });
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B4Agents()
		{
			Start();
			string pipe = "GtkSharpSteticDesigner-memory-" + Guid.NewGuid().ToString("N");
			Window.AcceptAgents(pipe);
			var closed = new List<WeakReference>();
			var measured = Measurement.Run("B4 agents", Measurement.Repeats(10, 50), i => {
				Designer.Wait(WorkAsAgentAsync(pipe, i));
				for(int wait = 0; Model.AgentStatus.Length > 0 && wait < 100; wait++)
					Designer.Pause(20);
				Assert.That(Model.AgentStatus, Is.Empty, "the agent has disconnected");
				Assert.That(Model.IsModified, Is.False);
				Switch(closed);
			}, warmUp: Measurement.Repeats(5, 10), step: 2, settle: Designer.Idle);
			Assert.That(AliveInTheEnd(closed, 0), Is.Zero, "parts of closed solutions");
			measured.AssertManaged(Measurement.IsFull ? 60 : 200);
			measured.AssertObjects();
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private void Switch(List<WeakReference> closed)
		{
			closed.AddRange(designer.PartsOfSolution());
			designer.Open(samples.Second);
			closed.AddRange(designer.PartsOfSolution());
			designer.Open(samples.First);
			designer.Show("App.First");
		}

		/// <summary>Someone holds an arrow key, and every edit wants a picture.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void B5EditsWithoutWaiting()
		{
			Measurement.OnlyFull();
			Start();
			designer.Show("App.Large");
			var process = Process.GetCurrentProcess();
			var measured = Measurement.Run("B5 200 edits without waiting", 10, series => {
				var watch = Stopwatch.StartNew();
				var edits = new List<Task>();
				int threads = 0;
				for(int i = 0; i < 200; i++) {
					string text = "Text " + series + " " + i;
					edits.Add(Model.EditAsync(e => {
						e.SetProperty("label1", "LabelProp", text);
						return null;
					}));
				}
				long made = watch.ElapsedMilliseconds;
				var all = Task.WhenAll(edits);
				while(!all.IsCompleted) {
					process.Refresh();
					threads = Math.Max(threads, process.Threads.Count);
					Designer.Pause(100);
				}
				Designer.Wait(all);
				Assert.That(Model.Picture, Is.Not.Null);
				Assert.That(Model.IsBusy, Is.False);
				TestContext.WriteLine("Series " + series + ": edits " + made + " ms, the last picture " + watch.ElapsedMilliseconds + " ms, the most threads " + threads);
				// The pool lets idle threads go after some time
				Designer.Pause(30000);
			}, warmUp: 1, step: 1, settle: Designer.Idle);
			measured.AssertObjects();
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B6Dialogs()
		{
			Start();
			designer.Edit(e => e.SetProperty("panel1", "Visible", "False"));
			var server = new AgentServer(Paths.AgentServer, Path.Combine(samples.Root, "mcp"), Path.Combine(samples.Root, "no-claude.exe"));
			var update = new CodeUpdate { Id = "App.Large", Entry = new SnapshotEntry("", "class A { int b; }", null) };
			update.Compare("class A { int a; }");
			var dialogs = new Dictionary<string, Func<Window>> {
				["new view"] = () => new NewViewDialog(Model, Model.CurrentItem),
				["rename"] = () => new RenameDialog(Model, Model.CurrentItem),
				["code update"] = () => new CodeUpdateDialog(new[] { update }, CodeQuestion.Edit),
				["icon"] = () => new IconDialog(Model, "stock:gtk-add Menu"),
				["project icons"] = () => new ProjectIconsWindow(Model),
				["editor"] = () => new EditorDialog(""),
				["agent"] = () => new AgentDialog(server, Model),
				["about"] = () => new AboutWindow()
			};
			foreach(var dialog in dialogs) {
				var closed = new List<WeakReference>();
				var measured = Measurement.Run("B6 " + dialog.Key, Measurement.Repeats(10, 100), i => OpenAndClose(dialog.Value, closed), warmUp: Measurement.Repeats(5, 20), step: Measurement.Repeats(2, 10), settle: Designer.Idle);
				// The last window may still be the focused one
				Assert.That(AliveInTheEnd(closed, 1), Is.LessThanOrEqualTo(1), "closed windows: " + dialog.Key);
				measured.AssertManaged(Measurement.IsFull ? 20 : 400);
				measured.AssertObjects(25);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private void OpenAndClose(Func<Window> create, List<WeakReference> closed)
		{
			var dialog = Designer.Outside(create());
			dialog.Owner = Window;
			dialog.Loaded += async (s, e) => {
				// The lists and pictures of the dialog are read after it appears
				await Task.Delay(Measurement.IsFull ? 150 : 50);
				dialog.Close();
			};
			dialog.ShowDialog();
			closed.Add(new WeakReference(dialog));
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void B7SearchAndGroups()
		{
			Measurement.OnlyFull();
			Start();
			Window.RightTabs.SelectedItem = Window.ControlsPage;
			var measured = Measurement.Run("B7 search and groups", 200, i => {
				foreach(var text in new[] { "l", "la", "" }) {
					Model.Search = text;
					Model.PaletteSearch = text;
					Designer.Idle();
				}
				Model.ExpandPalette(i % 2 == 0);
				Model.GroupByNamespace = i % 4 < 2;
				foreach(var project in Model.Projects)
					project.Group.IsExpanded = !project.Group.IsExpanded;
				Designer.Idle();
			}, settle: Designer.Idle);
			measured.AssertManaged(5);
			measured.AssertMemory(100);
			measured.AssertObjects();
		}

		/// <summary>The window looks for changes on disk every two seconds. See idle.ps1.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void B8Idle()
		{
			if(!int.TryParse(Environment.GetEnvironmentVariable("STETIC_MEMORY_IDLE_MINUTES"), out int minutes))
				Assert.Ignore("Set STETIC_MEMORY_IDLE_MINUTES or use idle.ps1");
			Start();
			var renderer = RenderingMemoryTests.ProcessOf(designer.Renderer);
			var drawing = new Measurement("B8 idle, the rendering process");
			// A sample every half a minute, the first two minutes are the warm-up
			var measured = Measurement.Run("B8 idle, per half a minute", minutes * 2, i => {
				Designer.Pause(30000);
				if(i >= 4)
					drawing.Add(Sample.Of(renderer, i, false));
			}, warmUp: 4, step: 1, settle: Designer.Idle);
			drawing.Report();
			measured.AssertManaged(5);
			measured.AssertMemory(50);
			measured.AssertObjects();
			drawing.AssertMemory(10);
			drawing.AssertObjects();
		}
	}
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>What would grow during a long session.</summary>
	public class HistoryMemoryTests
	{
		private static ViewEditor Editor(out SteticView view)
		{
			var document = SteticDocument.Parse("<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\"><child><widget class=\"Gtk.Label\" id=\"label1\"><property name=\"LabelProp\">0</property></widget></child></widget></stetic-interface>");
			var catalog = Fixture.Sample.NewCatalog();
			view = document.Views[0];
			return new ViewEditor(document, view, catalog, new Conventions(document, catalog));
		}

		private static int Undone(ViewEditor editor)
		{
			int steps = 0;
			for(; editor.CanUndo; steps++)
				editor.Undo();
			return steps;
		}

		[Test]
		public void OldStepsOfUndoAreForgotten()
		{
			var editor = Editor(out var view);
			editor.HistoryLimit = 1;
			for(int i = 1; i <= 50; i++)
				editor.SetProperty("label1", "LabelProp", i.ToString());
			editor.Together("task", () => {
				editor.Rename("label1", "title");
				editor.SetProperty("title", "LabelProp", "last");
				return 0;
			});
			Assert.That(editor.IsLast("task"), "the newest task stays known");
			Assert.That(Undone(editor), Is.EqualTo(20), "a few steps stay whatever their size");
			Assert.That(view.Element.InnerText, Is.EqualTo("31"));
			while(editor.CanRedo)
				editor.Redo();
			Assert.That(view.Element.InnerText, Is.EqualTo("last"));
			Assert.That(editor.RenamedMembers.Select(r => r.Key + " " + r.Value), Is.EqualTo(new[] { "label1 title" }));
		}

		[Test]
		public void SmallViewsKeepTheWholeHistory()
		{
			var editor = Editor(out _);
			for(int i = 1; i <= 50; i++)
				editor.SetProperty("label1", "LabelProp", i.ToString());
			Assert.That(Undone(editor), Is.EqualTo(50));
		}

		[Test]
		public void RenderingProcessThatGrewTooMuchIsStartedAnew()
		{
			using(var project = new TempProject())
			using(var client = new RenderClient(Paths.Renderer)) {
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface />");
				var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "", IconSize = "Menu" };
				int Draw()
				{
					Assert.That(client.Render(request).Error, Is.Empty);
					return ((Process)typeof(RenderClient).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client)).Id;
				}
				int first = Draw();
				Assert.That(Draw(), Is.EqualTo(first));
				client.MemoryLimit = 1;
				Assert.That(Draw(), Is.Not.EqualTo(first));
			}
		}

		[Test]
		public async Task ObsoleteRequestsAreNotDrawn()
		{
			using(var project = new TempProject())
			using(var client = new RenderClient(Paths.Renderer)) {
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface />");
				var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "", IconSize = "Menu" };
				int last = 0;
				var requests = Enumerable.Range(1, 200).Select(i => {
					last = i;
					return client.RenderAsync(request, () => i != last);
				}).ToList();
				var results = await Task.WhenAll(requests);
				Assert.That(results.Last().Icons, Is.Not.Empty);
				// Only the first one could begin before the others were made
				Assert.That(results.Count(r => r != null), Is.LessThanOrEqualTo(2));
			}
		}
	}

	public partial class SolutionTests
	{
		[Test]
		public async Task NothingKeepsAClosedSolution()
		{
			await CommitGeneratedCodeAsync();
			await model.OpenAsync(Solution);
			var closed = await UseAndRememberAsync();

			string other = Path.Combine(temp.Root, "Alone");
			Write(Path.Combine(other, "Alone.csproj"), Project("Alone", ""));
			Write(Path.Combine(other, @"gtk-gui\gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"Alone.View\" design-size=\"100 100\"><child><placeholder /></child></widget></stetic-interface>");
			await model.OpenAsync(Path.Combine(other, "Alone.csproj"));
			await model.ShowAsync("Alone.View");

			// Background work of the closed solution may still be going on
			var watch = Stopwatch.StartNew();
			do {
				await Task.Delay(100);
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();
			} while(closed.IsAlive && watch.ElapsedMilliseconds < 15000);
			Assert.That(closed.IsAlive, Is.False);
		}

		/// <summary>Kept apart so that the test itself holds no reference.</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		private async Task<WeakReference> UseAndRememberAsync()
		{
			await model.ShowAsync("App.Third");
			await model.RememberCodeAsync();
			await EditByAgent("App.Third", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "x"));
			await Ask("undo_task", "view", "App.Third");
			await model.ShowAsync("Lib.Panel");
			return new WeakReference(model.CurrentItem.Project);
		}
	}
}

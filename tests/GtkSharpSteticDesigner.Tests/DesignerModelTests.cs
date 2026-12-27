using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The behaviour of the window without the window itself, on a copy of a small project.</summary>
	public class DesignerModelTests
	{
		private const string View = "Sample.Views.FilterView";
		private readonly Fixture fixture = Fixture.Get("Sample.Views");
		private TempProject project;
		private DesignerModel model;

		[SetUp]
		public void SetUp()
		{
			project = new TempProject();
			foreach(var file in fixture.Files.Where(f => f.Key != "types.txt"))
				File.WriteAllBytes(project.File(file.Key), file.Value);
			model = new DesignerModel(new RenderClient(Paths.Renderer), f => fixture.NewCatalog());
		}

		[TearDown]
		public void TearDown()
		{
			model.Dispose();
			project.Dispose();
		}

		private void EditStetic(Func<string, string> edit)
		{
			string path = project.File("gui.stetic"), text = File.ReadAllText(path), changed = edit(text);
			Assert.That(changed, Is.Not.EqualTo(text));
			File.WriteAllText(path, changed);
			File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
		}

		[Test]
		public async Task OpeningShowsViewsAndPicture()
		{
			await model.OpenAsync(project.Root);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.Views.Count, Is.EqualTo(6));
			Assert.That(model.CurrentView, Is.Null);
			await model.ShowAsync(View);
			Assert.That(model.Error, Is.Empty);
			Assert.That(model.Picture.Png, Is.Not.Empty);
			Assert.That(model.CodeStatus, Is.EqualTo("The code matches the markup"));
			Assert.That(model.IsBusy, Is.False);
		}

		[Test]
		public async Task ViewIsFoundByItsSourceFile()
		{
			await model.OpenAsync(project.File(View + ".cs"));
			Assert.That(model.CurrentView, Is.EqualTo(View));

			Directory.CreateDirectory(Path.Combine(project.Root, "Filters"));
			string source = Path.Combine(project.Root, "Filters", "Any.cs");
			File.WriteAllText(source, "namespace Sample.Views\n{\n\tpublic partial class FilterListView : Gtk.Bin { }\n}");
			await model.OpenAsync(source);
			Assert.That(model.CurrentView, Is.EqualTo("Sample.Views.FilterListView"));
		}

		[Test]
		public async Task SearchMatchesEveryPart()
		{
			await model.OpenAsync(project.Root);
			model.Search = "list filter";
			Assert.That(model.Views, Is.EqualTo(new[] { "Sample.Views.FilterListView" }));
			model.Search = "";
			Assert.That(model.Views.Count, Is.EqualTo(6));
		}

		[Test]
		public async Task SelectionShowsProperties()
		{
			await model.OpenAsync(project.File(View + ".cs"));
			var node = model.Root.All().First(n => n.Markup["signal"] != null || n.Children.Count == 0);
			await model.SelectAsync(node.Id);
			Assert.That(model.Selected.Id, Is.EqualTo(node.Id));
			Assert.That(model.Details.First().Value, Is.EqualTo(node.Id));
			Assert.That(model.Details.Select(d => d.Group), Does.Contain("Packing"));
			await model.SelectAsync("no such element");
			Assert.That(model.Selected.Id, Is.EqualTo(node.Id));
		}

		[Test]
		public async Task FileChangeKeepsViewAndSelection()
		{
			await model.OpenAsync(project.File(View + ".cs"));
			string id = model.Root.Children[0].Id;
			await model.SelectAsync(id);
			EditStetic(t => t.Replace("<property name=\"Spacing\">6</property>", "<property name=\"Spacing\">60</property>"));
			await model.ReloadAsync();
			Assert.That(new[] { model.CurrentView, model.Selected.Id }, Is.EqualTo(new[] { View, id }));
			Assert.That(model.CodeStatus, Does.StartWith("Differences between the code"));
			Assert.That(model.CodeDifferences, Is.Not.Empty);
		}

		[Test]
		public async Task HalfWrittenFileKeepsPreviousState()
		{
			await model.OpenAsync(project.File(View + ".cs"));
			string good = File.ReadAllText(project.File("gui.stetic"));
			File.WriteAllText(project.File("gui.stetic"), good.Substring(0, good.Length / 2));
			await model.ReloadAsync();
			Assert.That(model.Error, Is.Not.Empty);
			Assert.That(new object[] { model.CurrentView, model.Views.Count }, Is.EqualTo(new object[] { View, 6 }));
			File.WriteAllText(project.File("gui.stetic"), good);
			await model.ReloadAsync();
			Assert.That(model.Error, Is.Empty);
		}

		[Test]
		public async Task DeletedViewIsClosed()
		{
			await model.OpenAsync(project.File(View + ".cs"));
			EditStetic(t => t.Replace("id=\"" + View + "\"", "id=\"Other\""));
			await model.ReloadAsync();
			Assert.That(model.CurrentView, Is.Null);
			Assert.That(model.Views, Does.Contain("Other"));
		}

		[Test]
		public async Task FastSwitchingEndsOnTheLastView()
		{
			await model.OpenAsync(project.Root);
			var tasks = model.Views.ToList().Select(v => model.ShowAsync(v)).ToArray();
			await Task.WhenAll(tasks);
			Assert.That(model.CurrentView, Is.EqualTo(model.Views.Last()));
			Assert.That(model.Picture.Elements.First().Id, Is.EqualTo(model.CurrentView));
			Assert.That(model.IsBusy, Is.False);
		}

		[Test]
		public async Task ViewingChangesNothingOnDisk()
		{
			await model.OpenAsync(project.Root);
			foreach(var view in model.Views.ToList())
				await model.ShowAsync(view);
			foreach(var file in fixture.Files.Where(f => f.Key != "types.txt"))
				Assert.That(File.ReadAllBytes(project.File(file.Key)).SequenceEqual(file.Value), file.Key);
			Assert.That(Directory.GetFiles(project.GtkGui).Length, Is.EqualTo(fixture.Files.Count - 1));
		}

		[Test]
		public async Task WrongPathIsExplained()
		{
			await model.OpenAsync(Path.GetTempPath());
			Assert.That(model.Error, Does.Contain("gui.stetic"));
		}
	}

	/// <summary>Waiting and window screenshots in tests.</summary>
	internal static class WindowPicture
	{
		public static void Wait(Task task)
		{
			var frame = new DispatcherFrame();
			task.ContinueWith(t => frame.Continue = false);
			Dispatcher.PushFrame(frame);
			task.GetAwaiter().GetResult();
		}

		public static void Save(Window window, string path)
		{
			var content = (FrameworkElement)window.Content;
			var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(content);
			var encoder = new PngBitmapEncoder();
			encoder.Frames.Add(BitmapFrame.Create(bitmap));
			using(var file = File.Create(path))
				encoder.Save(file);
		}
	}
}

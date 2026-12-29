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
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public static class Paths
	{
		public static string Repository
		{
			get {
				string directory = TestContext.CurrentContext.TestDirectory;
				while(!File.Exists(Path.Combine(directory, "GtkSharpSteticDesigner.sln")))
					directory = Path.GetDirectoryName(directory);
				return directory;
			}
		}

		/// <summary>Debug or Release, the same as that of the tests.</summary>
		private static string Configuration => Path.GetFileName(Path.GetDirectoryName(TestContext.CurrentContext.TestDirectory));
		private static string Program(string project, string file) => Path.Combine(Repository, "src", "GtkSharpSteticDesigner." + project, "bin", Configuration, "net48", file);

		public static string Renderer => Program("Render", "stetic-render.exe");
		public static string Renamer => Program("Rename", "stetic-rename.exe");
	}

	/// <summary>A temporary project folder, deleted after the test.</summary>
	public sealed class TempProject : IDisposable
	{
		public readonly string Root = Path.Combine(Path.GetTempPath(), "stetic-" + Guid.NewGuid().ToString("N"));

		public TempProject() => System.IO.Directory.CreateDirectory(GtkGui);

		public string GtkGui => Path.Combine(Root, "gtk-gui");
		public string File(string name) => Path.Combine(GtkGui, name);
		public void Dispose()
		{
			// Git makes its objects read-only
			foreach(var file in System.IO.Directory.GetFiles(Root, "*", SearchOption.AllDirectories))
				System.IO.File.SetAttributes(file, FileAttributes.Normal);
			// Git started by a closed window may still be working in the folder
			for(int i = 0; ; i++) {
				try {
					System.IO.Directory.Delete(Root, true);
					return;
				} catch(IOException) when(i < 50) {
					System.Threading.Thread.Sleep(100);
				}
			}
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

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

[assembly: Parallelizable(ParallelScope.Fixtures)]

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>A saved snapshot of a real project: gui.stetic, the code from MonoDevelop and information about the controls.</summary>
	public sealed class Fixture
	{
		private static readonly Dictionary<string, Lazy<Fixture>> all = new[] { "Sample", "Sample.Views" }
			.ToDictionary(n => n, n => new Lazy<Fixture>(() => new Fixture(n)));

		public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
		public readonly string Name;

		private Fixture(string name)
		{
			Name = name;
			using(var archive = ZipFile.OpenRead(Path.Combine(Folder, name + ".zip"))) {
				foreach(var entry in archive.Entries) {
					using(var stream = entry.Open())
					using(var memory = new MemoryStream()) {
						stream.CopyTo(memory);
						Files[entry.FullName] = memory.ToArray();
					}
				}
			}
		}

		public static string Folder => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures");
		public static Fixture Get(string name) => all[name].Value;

		public string Text(string file) => new StreamReader(new MemoryStream(Files[file]), Encoding.UTF8).ReadToEnd();
		public TypeCatalog NewCatalog() => new SnapshotTypeCatalog(new StringReader(Text("types.txt")));
		public SteticDocument NewDocument() => SteticDocument.Parse(Files["gui.stetic"]);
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
}

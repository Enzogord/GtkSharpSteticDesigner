using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

[assembly: Parallelizable(ParallelScope.Fixtures)]

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>
	/// An invented project: gui.stetic, its code and information about the controls. The library with its controls is Sample.Widgets.cs.
	/// The code has the same meaning as that of the original Stetic, except that the first button of a radio group is not made active twice.
	/// </summary>
	public sealed class Fixture
	{
		private static readonly Lazy<Fixture> sample = new Lazy<Fixture>(() => new Fixture());

		public readonly IReadOnlyDictionary<string, byte[]> Files;

		private Fixture() => Files = Directory.GetFiles(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Sample")).ToDictionary(Path.GetFileName, File.ReadAllBytes);

		public static Fixture Sample => sample.Value;

		public string Text(string file) => new StreamReader(new MemoryStream(Files[file]), Encoding.UTF8).ReadToEnd();
		public TypeCatalog NewCatalog() => new SnapshotTypeCatalog(new StringReader(Text("types.txt")));
		public SteticDocument NewDocument() => SteticDocument.Parse(Files["gui.stetic"]);
	}
}

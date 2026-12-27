using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Cli;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The command line and the replacement of manual edits on a temporary copy of a small project.</summary>
	public class CommandTests
	{
		private const string View = "Sample.Views.FilterView";
		private readonly Fixture fixture = Fixture.Get("Sample.Views");
		private TempProject project;
		private StringWriter output;
		private StringWriter error;

		[SetUp]
		public void SetUp()
		{
			project = new TempProject();
			foreach(var file in fixture.Files.Where(f => f.Key != "types.txt"))
				File.WriteAllBytes(project.File(file.Key), file.Value);
		}

		[TearDown]
		public void TearDown() => project.Dispose();

		private int Run(params string[] args)
		{
			output = new StringWriter();
			error = new StringWriter();
			return Program.Run(args, output, error, path => SteticProject.Open(path, fixture.NewCatalog()));
		}

		private Dictionary<string, string> Contents() => Directory.GetFiles(project.GtkGui).ToDictionary(Path.GetFileName, f => Convert.ToBase64String(File.ReadAllBytes(f)));

		private void Edit(Func<string, string> edit)
		{
			string text = File.ReadAllText(project.File(View + ".cs"));
			string changed = edit(text);
			Assert.That(changed, Is.Not.EqualTo(text));
			File.WriteAllText(project.File(View + ".cs"), changed);
		}

		[Test]
		public void CheckReportsSuccessAndWritesNothing()
		{
			var before = Contents();
			Assert.That(Run("check", project.Root), Is.EqualTo(Program.Success), output.ToString() + error);
			Assert.That(Contents(), Is.EqualTo(before));
		}

		[Test]
		public void CheckFindsManualEdit()
		{
			Edit(t => t.Replace("Spacing = 6", "Spacing = 7"));
			var before = Contents();
			Assert.That(Run("check", project.Root, View), Is.EqualTo(Program.HasDifferences));
			Assert.That(output.ToString(), Does.Contain("Spacing=7"));
			Assert.That(Contents(), Is.EqualTo(before));
		}

		[Test]
		public void ManualEditIsReplaced()
		{
			Edit(t => t.Replace("Spacing = 6", "Spacing = 7"));
			var before = Contents();
			Assert.That(Run("generate", project.Root, View), Is.EqualTo(Program.Success));
			Assert.That(Changed(before), Is.EqualTo(new[] { View + ".cs" }));
			Assert.That(Run("check", project.Root), Is.EqualTo(Program.Success));
		}

		[Test]
		public void EquivalentFileIsLeftAlone()
		{
			Edit(t => t.Replace("\t", "    "));
			var before = Contents();
			Assert.That(Run("generate", project.Root, View), Is.EqualTo(Program.Success));
			Assert.That(Contents(), Is.EqualTo(before));
		}

		[Test]
		public void SharedGroupOfActionsIsCheckedAndWritten()
		{
			string file = project.File("gui.stetic");
			File.WriteAllText(file, File.ReadAllText(file).Replace("</configuration>", "</configuration>\n  <action-group name=\"Shared\"><action id=\"act1\"><property name=\"Type\">Action</property></action></action-group>"));
			Assert.That(Run("check", project.Root), Is.EqualTo(Program.HasDifferences));
			Assert.That(output.ToString(), Does.Contain("Shared: the code file is missing"));
			Assert.That(Run("generate", project.Root, "Shared"), Is.EqualTo(Program.Success));
			Assert.That(Run("generate", project.Root, SteticProject.SharedFile), Is.EqualTo(Program.Success));
			Assert.That(Run("check", project.Root), Is.EqualTo(Program.Success), output.ToString() + error);
		}

		[Test]
		public void MissingFileIsCreated()
		{
			File.Delete(project.File(View + ".cs"));
			Assert.That(Run("generate", project.Root, View), Is.EqualTo(Program.Success));
			Assert.That(File.ReadAllText(project.File(View + ".cs")), Is.EqualTo(fixture.Text(View + ".cs")));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void BomAndLineEndingsOfTheFileAreKept(bool windows)
		{
			string text = fixture.Text(View + ".cs").Replace("Spacing = 6", "Spacing = 7").Replace("\n", windows ? "\r\n" : "\n");
			File.WriteAllText(project.File(View + ".cs"), text, new UTF8Encoding(windows));
			Run("generate", project.Root, View);
			var bytes = File.ReadAllBytes(project.File(View + ".cs"));
			Assert.That(bytes[0] == 0xEF, Is.EqualTo(windows));
			Assert.That(Encoding.UTF8.GetString(bytes).Contains("\r\n"), Is.EqualTo(windows));
		}

		[Test]
		public void ProjectIsFoundFromAnyFileInside()
		{
			Directory.CreateDirectory(Path.Combine(project.Root, "Dialogs"));
			string source = Path.Combine(project.Root, "Dialogs", "View.cs");
			File.WriteAllText(source, "");
			Assert.That(SteticProject.FindSteticFile(source), Is.EqualTo(project.File("gui.stetic")));
		}

		[Test]
		public void ErrorsHaveTheirOwnCode()
		{
			Assert.That(Run(), Is.EqualTo(Program.Failure));
			Assert.That(Run("check", project.Root, "No.Such"), Is.EqualTo(Program.Failure));
			Assert.That(error.ToString(), Does.Contain("No.Such"));
			File.WriteAllText(project.File("gui.stetic"), "<stetic-interface>");
			Assert.That(Run("check", project.Root), Is.EqualTo(Program.Failure));
		}

		private IEnumerable<string> Changed(Dictionary<string, string> before) => Contents().Where(f => before[f.Key] != f.Value).Select(f => f.Key);
	}
}

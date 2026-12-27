using System;
using System.CodeDom.Compiler;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CSharp;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class NewViewTests
	{
		private const string Items = @"<Project ToolsVersion=""4.0"" xmlns=""http://schemas.microsoft.com/developer/msbuild/2003"">
  <PropertyGroup>
    <RootNamespace>My.App</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include=""Program.cs"" />
    <Compile Include=""Views\Orders\OrderView.cs"" />
    <Compile Include=""gtk-gui\My.App.Views.Orders.OrderView.cs"" />
    <!-- <Compile Include=""Views\Orders\Old.cs"" /> -->
    <Compile Include=""Other\Last.cs"" />
  </ItemGroup>
</Project>";
		private const string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <widget class=\"Gtk.Bin\" id=\"My.App.Views.Orders.OrderView\" design-size=\"100 100\">\n    <property name=\"MemberName\" />\n  </widget></stetic-interface>";
		private static readonly TypeCatalog catalog = Fixture.Get("Sample").NewCatalog();
		private TempProject temp;

		[SetUp]
		public void SetUp()
		{
			temp = new TempProject();
			Write(Items, Stetic);
		}

		[TearDown]
		public void TearDown() => temp.Dispose();

		private string ProjectFile => Path.Combine(temp.Root, "App.csproj");
		private void Write(string project, string stetic, bool bom = false)
		{
			File.WriteAllText(ProjectFile, project.Replace("\r\n", "\n"), new UTF8Encoding(bom));
			File.WriteAllText(temp.File("gui.stetic"), stetic, new UTF8Encoding(bom));
		}

		private ProjectClasses Classes => new ProjectClasses(temp.File("gui.stetic"));
		private NewView View(string name = "NewOne", string folder = @"Views\Orders", ViewKind kind = ViewKind.Widget, string space = null) => new NewView(Classes, kind, name, folder, space ?? Classes.NamespaceOf(folder));
		private string[] AllFiles() => Directory.GetFileSystemEntries(temp.Root, "*", SearchOption.AllDirectories).Select(f => f.Substring(temp.Root.Length + 1)).OrderBy(f => f, StringComparer.Ordinal).ToArray();

		[Test]
		public void OnlyTheNewLinesAppear()
		{
			string code = View().Create(catalog);
			Assert.That(AllFiles(), Is.EqualTo(new[] { "App.csproj", "Views", @"Views\Orders", @"Views\Orders\NewOne.cs", "gtk-gui", @"gtk-gui\My.App.Views.Orders.NewOne.cs", @"gtk-gui\gui.stetic" }));
			string own = "    <Compile Include=\"gtk-gui\\My.App.Views.Orders.OrderView.cs\" />\n";
			Assert.That(File.ReadAllText(ProjectFile), Is.EqualTo(Items.Replace("\r\n", "\n").Replace(own, own + "    <Compile Include=\"Views\\Orders\\NewOne.cs\" />\n    <Compile Include=\"gtk-gui\\My.App.Views.Orders.NewOne.cs\" />\n")));
			Assert.That(File.ReadAllText(temp.File("gui.stetic")), Is.EqualTo(Stetic.Replace("</widget></stetic-interface>", "</widget>\n  " + View().Markup + "</stetic-interface>")));
			Assert.That(File.ReadAllText(temp.File("My.App.Views.Orders.NewOne.cs")), Is.EqualTo(code));
			Assert.That(File.ReadAllText(Path.Combine(temp.Root, @"Views\Orders\NewOne.cs")), Is.EqualTo("namespace My.App.Views.Orders\n{\n\t[System.ComponentModel.ToolboxItem(true)]\n\tpublic partial class NewOne : Gtk.Bin\n\t{\n\t\tpublic NewOne()\n\t\t{\n\t\t\tBuild();\n\t\t}\n\t}\n}\n"));

			var saved = SteticDocument.Load(temp.File("gui.stetic"));
			Assert.That(saved.Views.Select(v => v.Id), Is.EqualTo(new[] { "My.App.Views.Orders.OrderView", "My.App.Views.Orders.NewOne" }));
			Assert.That(saved.ToBytes(), Is.EqualTo(File.ReadAllBytes(temp.File("gui.stetic"))));
		}

		[Test]
		public void LineEndsAndByteOrderMarksStay()
		{
			Write(Items, Stetic, true);
			File.WriteAllText(ProjectFile, File.ReadAllText(ProjectFile).Replace("\n", "\r\n"), new UTF8Encoding(true));
			View().Create(catalog);
			foreach(var file in new[] { ProjectFile, temp.File("gui.stetic") })
				Assert.That(File.ReadAllBytes(file).Take(3), Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), file);
			foreach(var file in new[] { ProjectFile, Path.Combine(temp.Root, @"Views\Orders\NewOne.cs") })
				Assert.That(File.ReadAllText(file).Replace("\r\n", ""), Does.Not.Contain("\n"), file);
			Assert.That(File.ReadAllText(temp.File("gui.stetic")), Does.Not.Contain("\r"));
		}

		[TestCase("<stetic-interface />")]
		[TestCase("<stetic-interface>\n</stetic-interface>")]
		[TestCase("<stetic-interface>\n  <import />\n</stetic-interface>\n")]
		public void FirstViewOfAProject(string stetic)
		{
			Write(Items, stetic);
			View().Create(catalog);
			string text = File.ReadAllText(temp.File("gui.stetic"));
			Assert.That(SteticDocument.Parse(text).Views.Single().Id, Is.EqualTo("My.App.Views.Orders.NewOne"));
			Assert.That(text, Does.Contain("\n  <widget ").And.Contain("\n  </widget>\n</stetic-interface>"));
		}

		[Test]
		public void ProjectsThatTakeAllFilesAreNotChanged()
		{
			foreach(var project in new[] { "<Project Sdk=\"Microsoft.NET.Sdk\" />", "<Project><ItemGroup><Compile Include=\"**\\*.cs\" /></ItemGroup></Project>", "<Project><ItemGroup><Compile Include=\"Views/**/*.cs;gtk-gui\\*.cs\" /></ItemGroup></Project>" }) {
				Write(project, Stetic);
				string name = "View" + project.Length;
				View(name, @"Views\Orders").Create(catalog);
				Assert.That(File.ReadAllText(ProjectFile), Is.EqualTo(project));
			}
			Write("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup></Project>", Stetic);
			View("Last", "").Create(catalog);
			Assert.That(File.ReadAllText(ProjectFile), Does.Contain("<Compile Include=\"Last.cs\" />").And.Contain("<Compile Include=\"gtk-gui\\App.Last.cs\" />"));
		}

		[Test]
		public void FoldersAndNamespaces()
		{
			Assert.That(Classes.Folders, Is.EqualTo(new[] { "Other", @"Views\Orders" }));
			Assert.That(Classes.FolderOf("My.App.Views.Orders.OrderView"), Is.EqualTo(@"Views\Orders"));
			Assert.That(Classes.FolderOf("Unknown.View"), Is.Null);
			Assert.That(Classes.NamespaceOf(""), Is.EqualTo("My.App"));
			Assert.That(Classes.NamespaceOf(@"New folder/2nd\Views.Main"), Is.EqualTo("My.App.New_folder._2nd.Views.Main"));
			Assert.That(View("A", @" Views/Orders\ ").ClassInclude, Is.EqualTo(@"Views\Orders\A.cs"));
			Assert.That(View("A", "", space: "").Id, Is.EqualTo("A"));
		}

		[TestCase("", "Views", "My", "Enter the name of the class")]
		[TestCase("2a", "Views", "My", "2a cannot be a name of a class")]
		[TestCase("class", "Views", "My", "class cannot be a name of a class")]
		[TestCase("A", "Views", "My..App", "My..App cannot be a namespace")]
		[TestCase("A", @"..\Views", "My", "The folder must be inside the project")]
		[TestCase("A", @"C:\Views", "My", "The folder must be inside the project")]
		[TestCase("A", "gtk-gui", "My", "The gtk-gui folder is for generated code")]
		[TestCase("orderview", "Views", "My.App.Views.Orders", "The project already has My.App.Views.Orders.orderview")]
		[TestCase("A", "Views", "My", null)]
		public void ProblemsAreFoundBeforeWriting(string name, string folder, string space, string problem)
		{
			var view = View(name, folder, space: space);
			Assert.That(view.FindProblem(SteticDocument.Parse(Stetic)), Is.EqualTo(problem));
			if(problem == null)
				return;
			var before = AllFiles();
			Assert.That(() => view.Create(catalog), Throws.TypeOf<EditException>());
			Assert.That(AllFiles(), Is.EqualTo(before));
		}

		[Test]
		public void ExistingFilesAreNotReplaced()
		{
			File.WriteAllText(temp.File("My.App.Views.Orders.NewOne.cs"), "old");
			Assert.That(() => View().Create(catalog), Throws.TypeOf<EditException>().With.Message.Contains("already exists"));
			Assert.That(File.ReadAllText(temp.File("My.App.Views.Orders.NewOne.cs")), Is.EqualTo("old"));
			File.WriteAllText(Path.Combine(temp.Root, "Mine.cs"), "mine");
			Assert.That(() => View("Mine", "").Create(catalog), Throws.TypeOf<EditException>());
			Assert.That(File.ReadAllText(Path.Combine(temp.Root, "Mine.cs")), Is.EqualTo("mine"));
		}

		[TestCase("gui.stetic"), TestCase("csproj")]
		public void FailureLeavesTheProjectAsItWas(string locked)
		{
			var before = AllFiles();
			string file = locked == "csproj" ? ProjectFile : temp.File(locked);
			var view = View("NewOne", @"New\Deep");
			// The file can be read but not replaced
			using(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
				Assert.That(() => view.Create(catalog), Throws.InstanceOf<Exception>().And.Matches<Exception>(e => e is IOException || e is UnauthorizedAccessException));
			Assert.That(AllFiles(), Is.EqualTo(before));
			Assert.That(File.ReadAllText(ProjectFile), Is.EqualTo(Items.Replace("\r\n", "\n")));
			Assert.That(File.ReadAllText(temp.File("gui.stetic")), Is.EqualTo(Stetic));
		}

		/// <summary>Both halves of the class together, also where Gtk means another namespace.</summary>
		[Test]
		public void ClassesAreCompiled()
		{
			string gtk;
			try {
				gtk = SteticProject.FindGtk();
			} catch(DirectoryNotFoundException ex) {
				Assert.Ignore(ex.Message);
				return;
			}
			File.WriteAllText(ProjectFile, Items.Replace("Other", "Gtk"));
			foreach(ViewKind kind in Enum.GetValues(typeof(ViewKind)))
				foreach(var folder in new[] { @"Views\Orders", "Gtk", "" })
					View(kind + "In" + folder.Length, folder, kind).Create(catalog);
			var sources = Directory.GetFiles(temp.Root, "*.cs", SearchOption.AllDirectories);
			Assert.That(sources.Length, Is.EqualTo(18));
			string shared = temp.File("generated.cs");
			File.WriteAllText(shared, SharedCodeGenerator.Generate(SteticDocument.Load(temp.File("gui.stetic"))));
			var libraries = new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).Concat(new[] { "System.dll", Path.Combine(gtk, "..", "Mono.Posix", "Mono.Posix.dll"), Path.Combine(gtk, "Mono.Posix.dll") }.Where(f => f == "System.dll" || File.Exists(f)));
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromFile(new CompilerParameters(libraries.ToArray()) { GenerateInMemory = true, CompilerOptions = "/platform:x86" }, sources.Concat(new[] { shared }).ToArray());
				var errors = result.Errors.Cast<CompilerError>().Where(e => !e.IsWarning && !e.ErrorText.Contains("Mono")).Select(e => e.ToString()).ToList();
				Assert.That(errors, Is.Empty);
			}
		}
	}
}

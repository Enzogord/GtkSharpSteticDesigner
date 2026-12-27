using System.CodeDom.Compiler;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CSharp;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class NewMarkupTests
	{
		private const string Project = "<Project ToolsVersion=\"4.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <PropertyGroup>\r\n    <AssemblyName>App</AssemblyName>\r\n"
			+ "    <RootNamespace>App</RootNamespace>\r\n  </PropertyGroup>\r\n  <ItemGroup>\r\n    <Reference Include=\"gtk-sharp, Version=2.12.0.0\" />\r\n  </ItemGroup>\r\n  <ItemGroup>\r\n"
			+ "    <Compile Include=\"Program.cs\" />\r\n  </ItemGroup>\r\n</Project>\r\n";

		private TempProject temp;
		private string projectFile;

		[SetUp]
		public void SetUp()
		{
			temp = new TempProject();
			Directory.CreateDirectory(Path.Combine(temp.Root, "App"));
			projectFile = Path.Combine(temp.Root, "App", "App.csproj");
			File.WriteAllText(projectFile, Project);
		}

		[TearDown]
		public void TearDown() => temp.Dispose();

		private string InProject(string file) => Path.Combine(temp.Root, "App", file);

		[Test]
		public void OnlyGtkProjectsWithoutMarkupAreOffered()
		{
			Assert.That(NewMarkup.FindCandidate(projectFile), Is.EqualTo(projectFile));
			Assert.That(NewMarkup.FindCandidate(Path.GetDirectoryName(projectFile)), Is.EqualTo(projectFile));
			NewMarkup.Create(projectFile);
			Assert.That(NewMarkup.FindCandidate(projectFile), Is.Null);
			Assert.That(() => NewMarkup.Create(projectFile), Throws.TypeOf<EditException>());

			File.WriteAllText(InProject("Other.txt"), "");
			var other = Path.Combine(temp.Root, "Other.csproj");
			File.WriteAllText(other, "<Project><ItemGroup><Reference Include=\"System\" /></ItemGroup></Project>");
			Assert.That(NewMarkup.FindCandidate(other), Is.Null);
		}

		[Test]
		public async Task FirstViewsOfAnEmptyProjectCompile()
		{
			NewMarkup.Create(projectFile);
			Assert.That(File.ReadAllText(projectFile), Does.Contain("<Compile Include=\"gtk-gui\\generated.cs\" />").And.Contain("<GtkDesignInfo generateGettext=\"False\" />"));
			using(var model = new App.DesignerModel(new RenderClient(Paths.Renderer), (path, solution) => SteticProject.Open(path, solution).Catalog)) {
				await model.OpenAsync(projectFile);
				Assert.That(model.Error, Is.Empty);
				foreach(var view in new[] { Tuple(ViewKind.Dialog, "FirstDialog"), Tuple(ViewKind.Widget, "Panel"), Tuple(ViewKind.Window, "MainView") }) {
					await model.CreateViewAsync(model.SteticFile, new NewView(new ProjectClasses(model.SteticFile), view.Item1, view.Item2, "", "App"));
					Assert.That(model.Error, Is.Empty);
				}
			}
			string gtk = SteticProject.FindGtk();
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).Concat(new[] { "System.dll" }).ToArray()) { GenerateInMemory = true };
			var sources = Directory.GetFiles(Path.GetDirectoryName(projectFile), "*.cs", SearchOption.AllDirectories);
			Assert.That(sources.Select(Path.GetFileName), Is.SupersetOf(new[] { "generated.cs", "App.FirstDialog.cs", "FirstDialog.cs", "App.Panel.cs" }));
			using(var compiler = new CSharpCodeProvider())
				Assert.That(compiler.CompileAssemblyFromFile(parameters, sources).Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Select(e => e.ErrorText), Is.Empty);
		}

		private static System.Tuple<ViewKind, string> Tuple(ViewKind kind, string name) => System.Tuple.Create(kind, name);
	}
}

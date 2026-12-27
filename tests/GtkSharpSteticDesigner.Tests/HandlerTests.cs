using System;
using System.CodeDom.Compiler;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CSharp;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	public class HandlerTests
	{
		private const string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <widget class=\"Gtk.Bin\" id=\"App.View\" design-size=\"300 200\">\n    <property name=\"MemberName\" />\n    <child>\n"
			+ "      <widget class=\"Gtk.VBox\" id=\"box\">\n        <property name=\"MemberName\" />\n        <child>\n          <widget class=\"Gtk.Button\" id=\"button\">\n            <property name=\"MemberName\" />\n            <property name=\"Label\">Run</property>\n"
			+ "            <signal name=\"Pressed\" handler=\"OnOldPressed\" />\n          </widget>\n        </child>\n        <child>\n          <widget class=\"Gtk.TreeView\" id=\"tree\">\n            <property name=\"MemberName\" />\n          </widget>\n        </child>\n"
			+ "      </widget>\n    </child>\n  </widget>\n</stetic-interface>\n";
		private const string Code = "using System;\r\n\r\nnamespace App\r\n{\r\n\tpublic partial class View : Base\r\n\t{\r\n\t\tpublic View()\r\n\t\t{\r\n\t\t\tBuild();\r\n\t\t}\r\n\t}\r\n}\r\n";
		private const string BaseCode = "namespace App { public class Base : Gtk.Bin { protected void OnInherited(object sender, System.EventArgs e) { } } }";

		private TempProject temp;
		private DesignerModel model;

		private static string Renamer => Path.Combine(Paths.Repository, @"src\GtkSharpSteticDesigner.Rename\bin\Debug\net48\stetic-rename.exe");
		private string InRoot(string file) => Path.Combine(temp.Root, file);
		private string UserCode => File.ReadAllText(InRoot("View.cs"));

		[SetUp]
		public async Task SetUp()
		{
			temp = new TempProject();
			File.WriteAllText(temp.File("gui.stetic"), Stetic, new UTF8Encoding(false));
			File.WriteAllText(InRoot("View.cs"), Code, new UTF8Encoding(false));
			File.WriteAllText(InRoot("Base.cs"), BaseCode);
			File.WriteAllText(InRoot("App.csproj"), "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><AssemblyName>App</AssemblyName><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>"
				+ "<ItemGroup><Compile Include=\"View.cs\" /><Compile Include=\"Base.cs\" /><Compile Include=\"gtk-gui\\generated.cs\" /><Compile Include=\"gtk-gui\\App.View.cs\" /></ItemGroup></Project>");
			using(var project = SteticProject.Open(temp.File("gui.stetic")))
				foreach(var check in project.Document.Views.Select(project.Check).Concat(new[] { project.CheckShared() }))
					project.Write(check);
			model = new DesignerModel(new RenderClient(Paths.Renderer), (file, solution) => SteticProject.Open(file, solution).Catalog);
			model.Renamer = new CodeRenamer(Renamer);
			await model.OpenAsync(temp.File("App.View.cs"));
		}

		[TearDown]
		public void TearDown()
		{
			model.Dispose();
			temp.Dispose();
		}

		private DetailRow Row(string name) => model.Details.Single(d => d.Name == name);

		private async Task ConnectAsync(string element, string signal, string handler)
		{
			await model.SelectAsync(element);
			model.ShowAllProperties = true;
			Assert.That(await model.CommitAsync(Row(signal), handler), model.Error);
		}

		private void Compiles()
		{
			string gtk = SteticProject.FindGtk();
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).Concat(new[] { "System.dll" }).ToArray()) { GenerateInMemory = true };
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromFile(parameters, InRoot("View.cs"), InRoot("Base.cs"), temp.File("App.View.cs"), temp.File("generated.cs"));
				Assert.That(result.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Select(e => e.ErrorText), Is.Empty);
			}
		}

		[Test]
		public async Task SavingAddsMethodsOfNewSignalsOnce()
		{
			await ConnectAsync("button", "Clicked", "OnButtonClicked");
			await ConnectAsync("tree", "RowActivated", "OnTreeRowActivated");
			await ConnectAsync("button", "Released", "OnInherited");
			Assert.That(UserCode, Is.EqualTo(Code), "nothing is written before saving");
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(UserCode, Does.Contain("\t\t}\r\n\r\n\t\tprotected void OnButtonClicked(object sender, EventArgs e)\r\n\t\t{\r\n\t\t}\r\n\r\n\t\tprotected void OnTreeRowActivated(object sender, Gtk.RowActivatedArgs e)\r\n\t\t{\r\n\t\t}\r\n\t}"));
			Assert.That(UserCode, Does.Not.Contain("OnInherited").And.Not.Contain("OnOldPressed"), "the base class has the first one, the second one was connected before");
			Assert.That(model.Notice, Is.EqualTo("Added to View.cs: OnButtonClicked, OnTreeRowActivated"));

			await ConnectAsync("button", "Activated", "OnButtonClicked");
			string code = UserCode;
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(UserCode, Is.EqualTo(code));

			await model.SelectAsync("button");
			var place = await model.FindHandlerAsync(Row("Clicked"));
			Assert.That(place.IsNew, Is.False);
			Assert.That(code.Split('\n')[place.Line - 1], Does.Contain("OnButtonClicked("));

			await ConnectAsync("button", "Clicked", "");
			await ConnectAsync("button", "Activated", "");
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(UserCode, Is.EqualTo(code), "methods are not removed");
			Assert.That(model.Notice, Is.EqualTo("No longer connected, the methods stay in the code of App.View: OnButtonClicked"));
		}

		[Test]
		public async Task MissingMethodIsMarkedAndCreatedOnRequest()
		{
			await model.SelectAsync("button");
			var row = Row("Pressed");
			for(int i = 0; i < 100 && !row.IsWithoutMethod; i++)
				await Task.Delay(50);
			Assert.That(row.IsWithoutMethod);

			var place = await model.FindHandlerAsync(row);
			Assert.That(place.IsNew, model.Error);
			Assert.That(UserCode.Split('\n')[place.Line - 1], Does.Contain("protected void OnOldPressed(object sender, EventArgs e)"));
			Compiles();
		}

		[Test]
		public void MethodsOfBaseClassesAreNotMissing() =>
			Assert.That(EventHandlers.FindWithoutMethod(temp.File("gui.stetic"), "App.View", new[] { "OnInherited", "OnAbsent", "Build" }), Is.EqualTo(new[] { "OnAbsent", "Build" }));

		[TestCase("", "C:\\a b\\View.cs", "")]
		[TestCase("code -g \"{file}:{line}\"", "code", "-g \"C:\\a b\\View.cs:7\"")]
		[TestCase("\"C:\\Program Files\\rider64.exe\" --line {line} \"{file}\"", "C:\\Program Files\\rider64.exe", "--line 7 \"C:\\a b\\View.cs\"")]
		public void EditorCommandIsSplit(string command, string program, string arguments) =>
			Assert.That(EditorCommand.For(command, "C:\\a b\\View.cs", 7), Is.EqualTo(Tuple.Create(program, arguments)));
	}
}

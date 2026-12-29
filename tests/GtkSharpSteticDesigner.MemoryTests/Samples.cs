using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CSharp;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	public static class Paths
	{
		private static string Folder => Path.GetDirectoryName(typeof(Paths).Assembly.Location);
		private static string Repository => Path.GetFullPath(Path.Combine(Folder, @"..\..\..\..\.."));
		/// <summary>Debug or Release, the same as that of the tests.</summary>
		private static string Configuration => Path.GetFileName(Path.GetDirectoryName(Folder));
		private static string App => Path.Combine(Repository, @"src\GtkSharpSteticDesigner.App\bin", Configuration, "net48");
		public static string Renderer => Path.Combine(App, @"render\stetic-render.exe");
		public static string Renamer => Path.Combine(App, @"rename\stetic-rename.exe");
		public static string AgentServer => Path.Combine(App, "mcp");
	}

	/// <summary>
	/// A temporary folder with two solutions. The first has a program and a library it uses, code written by hand and a git repository, the second has one project.
	/// </summary>
	public sealed class Samples : IDisposable
	{
		public readonly string Root = Path.Combine(Path.GetTempPath(), "stetic-memory-" + Guid.NewGuid().ToString("N"));

		public string First => Path.Combine(Root, "One", "One.sln");
		public string Second => Path.Combine(Root, "Two", "Two.sln");
		public string Settings => Path.Combine(Root, "settings.xml");
		private string InApp(string file) => Path.Combine(Root, @"One\App", file);
		private string InLib(string file) => Path.Combine(Root, @"One\Lib", file);
		public string AppStetic => InApp(@"gtk-gui\gui.stetic");
		private string LibStetic => InLib(@"gtk-gui\gui.stetic");
		public static readonly string[] Views = { "App.First", "App.Large", "App.Icons", "App.Menus", "App.Table" };

		public Samples()
		{
			Write(First, Solution("App", "Lib"));
			Write(InLib("Lib.csproj"), Project("Lib", "", "Panel.cs", @"gtk-gui\generated.cs", @"gtk-gui\Lib.Panel.cs"));
			Write(InLib("Panel.cs"), Class("Lib", "Panel"));
			Write(LibStetic, Markup.File(Markup.View("Lib.Panel", Markup.Label("label1", "Built text"))));
			var names = Views.Select(v => v.Substring(4)).ToList();
			Write(InApp("App.csproj"), Project("App", "<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />", names.Select(n => n + ".cs").Concat(new[] { @"gtk-gui\generated.cs" }).Concat(Views.Select(v => @"gtk-gui\" + v + ".cs")).ToArray()));
			foreach(var name in names)
				Write(InApp(name + ".cs"), Class("App", name));
			Write(AppStetic, Markup.File(Markup.View("App.First", Markup.Widget("Lib.Panel", "panel1")) + Markup.View("App.Large", Markup.Large(80), 700, 900) + Markup.View("App.Icons", Markup.Icons(20))
				+ Markup.WithMenu("App.Menus") + Markup.View("App.Table", Markup.Data), "    <widget-library name=\"../../Lib/bin/Debug/Lib.dll\" />\n"));
			BuildLibrary(0);
			Write(Second, Solution("Alone"));
			Write(Path.Combine(Root, @"Two\Alone\Alone.csproj"), Project("Alone", "", "View.cs", @"gtk-gui\generated.cs", @"gtk-gui\Alone.View.cs"));
			Write(Path.Combine(Root, @"Two\Alone\View.cs"), Class("Alone", "View"));
			Write(Path.Combine(Root, @"Two\Alone\gtk-gui\gui.stetic"), Markup.File(Markup.View("Alone.View", Markup.Large(20))));
			Generate(First, LibStetic, AppStetic);
			Generate(Second, Path.Combine(Root, @"Two\Alone\gtk-gui\gui.stetic"));
			Git("init -q");
			Git("add -A");
			Git("-c user.name=Test -c user.email=test@example.com -c commit.gpgsign=false commit -q -m Start");
		}

		private static void Generate(string solution, params string[] files)
		{
			foreach(var file in files)
				using(var project = SteticProject.Open(file, SteticSolution.Load(solution)))
					foreach(var check in project.Document.Views.Select(project.Check).Concat(new[] { project.CheckShared() }))
						project.Write(check);
		}

		private void Git(string arguments)
		{
			using(var git = Process.Start(new ProcessStartInfo("git", "-C \"" + Path.Combine(Root, "One") + "\" -c core.autocrlf=false " + arguments) { UseShellExecute = false, CreateNoWindow = true })) {
				git.WaitForExit();
				if(git.ExitCode != 0)
					throw new InvalidOperationException("git " + arguments);
			}
		}

		private static void Write(string file, string text)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, text, new UTF8Encoding(false));
		}

		private static string Solution(params string[] projects) => "Microsoft Visual Studio Solution File, Format Version 12.00\r\n"
			+ string.Join("", projects.Select((p, i) => "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"" + p + "\", \"" + p + "\\" + p + ".csproj\", \"{" + new string((char)('1' + i), 8) + "-1111-1111-1111-111111111111}\"\r\nEndProject\r\n"));

		private static string Project(string assembly, string references, params string[] sources) =>
			"<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><AssemblyName>" + assembly + "</AssemblyName><RootNamespace>" + assembly + "</RootNamespace><OutputPath>bin\\Debug</OutputPath></PropertyGroup><ItemGroup>"
			+ "<Reference Include=\"gtk-sharp, Version=2.12.0.0\" />" + references + string.Join("", sources.Select(s => "\r\n    <Compile Include=\"" + s + "\" />")) + "</ItemGroup></Project>";

		private static string Class(string space, string name) => "namespace " + space + "\r\n{\r\n\tpublic partial class " + name + " : Gtk.Bin\r\n\t{\r\n\t\tpublic " + name + "() { this.Build(); }\r\n\t}\r\n}\r\n";

		/// <summary>Builds the library, every version has another property.</summary>
		public void BuildLibrary(int version)
		{
			string gtk = SteticProject.FindGtk(), output = InLib(@"bin\Debug\Lib.dll");
			Directory.CreateDirectory(Path.GetDirectoryName(output));
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).ToArray(), output) { CompilerOptions = "/platform:x86 /target:library" };
			parameters.EmbeddedResources.Add(LibStetic);
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromSource(parameters, "namespace Lib { public class Panel : Gtk.Bin { public string Caption" + version + " { get; set; } Gtk.Widget child; public Panel() { Add(new Gtk.Label(\"Built text\")); ShowAll(); } "
					+ "protected override void OnAdded(Gtk.Widget w) { child = w; w.Parent = this; } protected override void OnSizeRequested(ref Gtk.Requisition r) { r = child.SizeRequest(); } protected override void OnSizeAllocated(Gdk.Rectangle a) { base.OnSizeAllocated(a); child.SizeAllocate(a); } } }");
				if(result.Errors.HasErrors)
					throw new InvalidOperationException(result.Errors.Cast<CompilerError>().First(e => !e.IsWarning).ToString());
			}
		}

		public void Dispose()
		{
			// Git makes its objects read-only
			foreach(var file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories))
				File.SetAttributes(file, FileAttributes.Normal);
			for(int i = 0; ; i++) {
				try {
					Directory.Delete(Root, true);
					return;
				} catch(Exception ex) when((ex is IOException || ex is UnauthorizedAccessException) && i < 100) {
					System.Threading.Thread.Sleep(100);
				}
			}
		}
	}

	/// <summary>Views made only of the standard controls.</summary>
	internal static class Markup
	{
		public static string Property(string name, string value) => "<property name=\"" + name + "\">" + value + "</property>";
		public static string Widget(string type, string id, string content = "") => "<widget class=\"" + type + "\" id=\"" + id + "\"><property name=\"MemberName\" />" + content + "</widget>";
		public static string Child(string widget, string packing = "") => "<child>" + widget + (packing.Length == 0 ? "" : "<packing>" + packing + "</packing>") + "</child>";
		public static string Label(string id, string text) => Widget("Gtk.Label", id, Property("LabelProp", text));

		public static string View(string id, string content, int width = 300, int height = 200) =>
			"  <widget class=\"Gtk.Bin\" id=\"" + id + "\" design-size=\"" + width + " " + height + "\">\n    <property name=\"MemberName\" />\n    " + Child(content) + "\n  </widget>\n";

		public static string File(string views, string libraries = "") => "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <configuration>\n    <images-root-path>..</images-root-path>\n  </configuration>\n  <import>\n" + libraries + "  </import>\n" + views + "</stetic-interface>";

		private static string Box(string id, IEnumerable<string> children) => Widget("Gtk.VBox", id, string.Join("", children.Select((c, i) => Child(c, Property("Position", i.ToString()) + Property("AutoSize", "False") + Property("Expand", "False") + Property("Fill", "False")))));

		public static string Large(int count) => Box("box", Enumerable.Range(1, count).Select(i => i % 4 == 0 ? Widget("Gtk.Entry", "entry" + i) : i % 4 == 1 ? Label("label" + i, "Text " + i) : i % 4 == 2 ? Widget("Gtk.CheckButton", "check" + i, Property("Label", "Choice " + i)) : Widget("Gtk.HSeparator", "line" + i)));

		private static readonly string[] stock = { "add", "remove", "open", "save", "delete", "copy", "cut", "paste", "find", "print", "apply", "cancel", "close", "edit", "execute", "help", "home", "refresh", "undo", "redo" };
		public static string Icons(int count) => Widget("Gtk.HBox", "icons", string.Join("", Enumerable.Range(0, count).Select(i => Child(Widget("Gtk.Image", "image" + i, Property("Pixbuf", "stock:gtk-" + stock[i % stock.Length] + " Menu")), Property("Position", i.ToString())))));

		/// <summary>Controls that a preview fills with data.</summary>
		public static string Data => Box("box", new[] { Widget("Gtk.Entry", "entry"), Label("label1", "label1"), Widget("Gtk.ComboBox", "combo"), Widget("Gtk.CheckButton", "check", Property("Label", "Paid")),
			Widget("Gtk.ScrolledWindow", "scroll", Child(Widget("Gtk.TreeView", "table"))) });

		public static string WithMenu(string id) => "  <widget class=\"Gtk.Bin\" id=\"" + id + "\" design-size=\"300 200\">\n    <action-group name=\"Default\">"
			+ string.Join("", new[] { "File", "Open", "Save", "Recent", "One" }.Select(a => "<action id=\"" + a + "Action\"><property name=\"Type\">Action</property><property name=\"Label\">" + a + "</property><property name=\"ShortLabel\">" + a + "</property></action>"))
			+ "</action-group>\n    <property name=\"MemberName\" />\n    <child>" + Widget("Gtk.VBox", "box", Child("<widget class=\"Gtk.MenuBar\" id=\"menubar1\"><property name=\"MemberName\" /><node name=\"menubar1\" type=\"Menubar\"><node type=\"Menu\" action=\"FileAction\">"
			+ "<node type=\"Menuitem\" action=\"OpenAction\" /><node type=\"Menuitem\" action=\"SaveAction\" /><node type=\"Menu\" action=\"RecentAction\"><node type=\"Menuitem\" action=\"OneAction\" /></node></node></node></widget>",
			Property("Position", "0") + Property("AutoSize", "True") + Property("Expand", "False") + Property("Fill", "False"))) + "</child>\n  </widget>\n";
	}
}

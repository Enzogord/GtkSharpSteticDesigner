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
	public class PaletteTests
	{
		private const string Stetic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <import>\n    <widget-library name=\"glade-sharp, Version=2.12.0.0\" />\n  </import>\n"
			+ "  <widget class=\"Gtk.Bin\" id=\"App.View\" design-size=\"200 100\">\n    <property name=\"MemberName\" />\n    <child>\n      <widget class=\"Gtk.VBox\" id=\"box\">\n        <property name=\"MemberName\" />\n        <child>\n          <placeholder />\n        </child>\n      </widget>\n    </child>\n  </widget>\n</stetic-interface>\n";

		private static string Build(TempProject temp)
		{
			string gtk = SteticProject.FindGtk(), output = Path.Combine(temp.Root, "Lib.dll");
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).Concat(new[] { "System.dll" }).ToArray(), output) { CompilerOptions = "/platform:x86 /target:library" };
			const string code = "namespace Lib { [System.ComponentModel.ToolboxItem(true)] public class Meter : Gtk.DrawingArea { } public class Helper : Gtk.DrawingArea { } "
				+ "[System.ComponentModel.ToolboxItem(true)] public abstract class Base : Gtk.HBox { } [System.ComponentModel.ToolboxItem(true)] public class NeedsName : Gtk.HBox { public NeedsName(string name) { } } "
				+ "[System.ComponentModel.ToolboxItem(true)] public class Popup : Gtk.Window { public Popup() : base(\"\") { } } }";
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromSource(parameters, code);
				Assert.That(result.Errors.Cast<CompilerError>().Where(e => !e.IsWarning), Is.Empty);
			}
			return output;
		}

		private static void Compile(string library, SteticDocument document, TypeCatalog catalog)
		{
			string gtk = SteticProject.FindGtk();
			var parameters = new CompilerParameters(new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll")).Concat(new[] { "System.dll", library }).ToArray()) { GenerateInMemory = true };
			using(var compiler = new CSharpCodeProvider()) {
				var result = compiler.CompileAssemblyFromSource(parameters, ViewCodeGenerator.Generate(document.Views[0].Element, catalog).Code,
					SharedCodeGenerator.Generate(document), "namespace App { public partial class View : Gtk.Bin { public View() { Build(); } } }");
				Assert.That(result.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Select(e => e.ErrorText), Is.Empty);
			}
		}

		[Test]
		public void UnusedControlOfALibraryIsOfferedAndListedWhenAdded()
		{
			using(var temp = new TempProject()) {
				string library = Build(temp), gtk = SteticProject.FindGtk(), file = temp.File("gui.stetic");
				File.WriteAllText(file, Stetic, new UTF8Encoding(false));
				var files = new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll"));
				using(var catalog = new AssemblyTypeCatalog(files, new[] { library }, new string[0])) {
					Assert.That(catalog.PaletteTypes, Is.EqualTo(new[] { "Lib.Meter" }));
					Assert.That(catalog.LibraryFile("Lib.Meter"), Is.EqualTo(library));
					Assert.That(catalog.LibraryFile("Gtk.Label"), Is.Null);

					var document = SteticDocument.Load(file);
					var editor = new ViewEditor(document, document.Views[0], catalog, new Conventions(document, catalog));
					editor.Add("Lib.Meter", "box");
					SteticProject.ListUsedLibraries(file, document, catalog);
					SteticProject.ListUsedLibraries(file, document, catalog);
					document.Save(file);
					Compile(library, document, catalog);
				}
				string saved = File.ReadAllText(file);
				Assert.That(saved, Does.Contain("Version=2.12.0.0\" />\n    <widget-library name=\"../Lib.dll\" />\n  </import>\n"));
				var reloaded = SteticDocument.Load(file);
				Assert.That(Markup.Widgets(reloaded.Views[0].Element).Select(w => w.Class()), Does.Contain("Lib.Meter"));
				Assert.That(SteticProject.ListedLibraries(file, reloaded).Single(), Is.EqualTo(Path.GetFullPath(library)));
			}
		}
	}
}

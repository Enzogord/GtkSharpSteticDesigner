using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace GtkSharpSteticDesigner.Core
{
	public enum CodeState { Same, Missing, Different }

	public sealed class ViewCheck
	{
		public string Id;
		public CodeState State;
		public string Code;
		public IReadOnlyList<string> Differences = new string[0];
		public IReadOnlyList<string> Warnings = new string[0];
	}

	/// <summary>A project on disk: gui.stetic, control libraries and the gtk-gui folder.</summary>
	public sealed class SteticProject : IDisposable
	{
		public const string SharedFile = "generated.cs";

		private SteticProject(string steticFile, SteticDocument document, TypeCatalog catalog, IReadOnlyList<string> libraries, IReadOnlyList<string> problems)
		{
			SteticFile = steticFile;
			Directory = Path.GetDirectoryName(steticFile);
			Document = document;
			Catalog = catalog;
			Libraries = libraries;
			Problems = problems;
		}

		public string SteticFile { get; }
		public string Directory { get; }
		public SteticDocument Document { get; }
		public TypeCatalog Catalog { get; }
		public IReadOnlyList<string> Libraries { get; }
		public IReadOnlyList<string> Problems { get; }

		public static SteticProject Open(string path) => Open(path, (SteticSolution)null);

		/// <summary>In a solution the libraries are taken from its projects.</summary>
		public static SteticProject Open(string path, SteticSolution solution)
		{
			string file = FindSteticFile(path);
			var document = SteticDocument.Load(file);
			var problems = new List<string>();
			var libraries = solution?.FindLibraries(file, document, problems) ?? FindLibraries(file, document, problems);
			string gtk = FindGtk();
			var gtkFiles = new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll"));
			// Windows of GTK# refer to Mono.Cairo, and not every project has a copy of it next to its libraries
			var own = new[] { "Mono.Cairo", "Mono.Posix" }.Select(n => Path.Combine(Path.GetDirectoryName(gtk), n)).Where(System.IO.Directory.Exists);
			return new SteticProject(file, document, new AssemblyTypeCatalog(gtkFiles, libraries, own) { Settings = DesignSettings.Read(file) }, libraries, problems);
		}

		/// <summary>Opens a project with a ready type catalog, without libraries.</summary>
		public static SteticProject Open(string path, TypeCatalog catalog)
		{
			string file = FindSteticFile(path);
			catalog.Settings = DesignSettings.Read(file);
			return new SteticProject(file, SteticDocument.Load(file), catalog, new string[0], new string[0]);
		}

		public void Dispose() => (Catalog as IDisposable)?.Dispose();

		/// <summary>Accepts gui.stetic, a project folder or any file inside the project.</summary>
		public static string FindSteticFile(string path)
		{
			path = Path.GetFullPath(path);
			if(File.Exists(path) && Path.GetFileName(path).Equals("gui.stetic", StringComparison.OrdinalIgnoreCase))
				return path;
			for(string directory = File.Exists(path) ? Path.GetDirectoryName(path) : path; directory != null; directory = Path.GetDirectoryName(directory)) {
				foreach(var candidate in new[] { Path.Combine(directory, "gui.stetic"), Path.Combine(directory, "gtk-gui", "gui.stetic") })
					if(File.Exists(candidate))
						return candidate;
			}
			throw new FileNotFoundException("gui.stetic was not found for " + path);
		}

		/// <summary>Adds the libraries of the controls in the changed views that the file does not list yet.</summary>
		public static void ListUsedLibraries(string file, SteticDocument document, TypeCatalog catalog, string only = null)
		{
			var listed = new HashSet<string>(ListedLibraries(file, document).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
			foreach(var type in document.Views.Where(v => v.IsModified && (only == null || v.Id == only)).SelectMany(v => Markup.Widgets(v.Element)).Select(w => w.Class()).Distinct().ToList()) {
				string library = catalog.LibraryFile(type);
				if(library != null && listed.Add(Path.GetFileName(library)))
					document.AddLibrary(Uri.UnescapeDataString(new Uri(file).MakeRelativeUri(new Uri(library)).ToString()));
			}
		}

		public static List<string> FindLibraries(string file, SteticDocument document, List<string> problems)
		{
			return FindLibraries(ListedLibraries(file, document), problems);
		}

		public static List<string> FindLibraries(IEnumerable<string> listed, List<string> problems)
		{
			return listed.Select(path => FindLibrary(path, problems)).Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		}

		/// <summary>Full paths of the libraries as they are written in gui.stetic.</summary>
		public static IEnumerable<string> ListedLibraries(string file, SteticDocument document) =>
			SteticDocument.Children(document.Xml.DocumentElement, "import").SelectMany(i => SteticDocument.Children(i, "widget-library")).Select(e => e.GetAttribute("name"))
				.Where(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
				.Select(n => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), n.Replace('/', '\\'))));

		internal static string FindLibrary(string path, List<string> problems)
		{
			if(File.Exists(path))
				return path;
			string other = FindOtherConfiguration(path);
			problems.Add(other == null ? "Library not found: " + path : "Instead of " + path + " used " + other);
			return other;
		}

		/// <summary>bin\Debug may be missing if the project is built in another configuration.</summary>
		private static string FindOtherConfiguration(string path)
		{
			string bin = Path.GetDirectoryName(Path.GetDirectoryName(path));
			if(!System.IO.Directory.Exists(bin))
				return null;
			return System.IO.Directory.GetDirectories(bin).Select(d => Path.Combine(d, Path.GetFileName(path))).Where(File.Exists)
				.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
		}

		public static string FindGtk()
		{
			using(var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
			using(var key = hive.OpenSubKey(@"SOFTWARE\Xamarin\GtkSharp\InstallFolder")) {
				string root = key?.GetValue(null) as string
					?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"GtkSharp\2.12");
				string result = Path.Combine(root, @"lib\gtk-sharp-2.0");
				if(!System.IO.Directory.Exists(result))
					throw new DirectoryNotFoundException("GTK# 2.12 was not found: " + result);
				return result;
			}
		}

		/// <summary>The view a file belongs to: the code from gtk-gui itself or the other half of the class in the project.</summary>
		public static string FindViewForFile(SteticDocument document, string file)
		{
			string name = Path.GetFileNameWithoutExtension(file);
			if(document.FindView(name) != null)
				return name;
			if(!File.Exists(file) || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
				return null;
			string code = File.ReadAllText(file);
			string space = Regex.Match(code, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline).Groups[1].Value;
			return Regex.Matches(code, @"\bclass\s+(\w+)").Cast<Match>().Select(m => (space.Length > 0 ? space + "." : "") + m.Groups[1].Value)
				.FirstOrDefault(id => document.FindView(id) != null);
		}

		public string CodeFile(string view) => Path.Combine(Directory, view + ".cs");

		public ViewCheck Check(SteticView view) => Check(view.Id, view.Element);

		/// <summary>Checks the code of a shared group of actions.</summary>
		public ViewCheck CheckGroup(XmlElement group) => Check(group.GetAttribute("name"), group);

		private ViewCheck Check(string id, XmlElement element)
		{
			var generated = ViewCodeGenerator.Generate(element, Catalog);
			var result = Compare(id, CodeFile(id), generated.Code);
			result.Warnings = generated.Warnings;
			return result;
		}

		public ViewCheck CheckShared() => Compare(SharedFile, Path.Combine(Directory, SharedFile), SharedCodeGenerator.Generate(Document, Catalog.Settings));

		public static ViewCheck Compare(string id, string file, string code)
		{
			var result = new ViewCheck { Id = id, Code = code, State = CodeState.Missing };
			if(File.Exists(file)) {
				result.Differences = CodeComparer.Differences(File.ReadAllText(file), code);
				result.State = result.Differences.Count == 0 ? CodeState.Same : CodeState.Different;
			}
			return result;
		}

		/// <summary>Writes the code of a view. The markup is the only source of truth: manual edits of the file are replaced.</summary>
		public void Write(ViewCheck check) => Write(Directory, check);

		public static void Write(string directory, ViewCheck check)
		{
			if(check.State == CodeState.Same)
				return;
			string file = Path.Combine(directory, check.Id == SharedFile ? SharedFile : check.Id + ".cs");
			bool bom = false;
			string code = check.Code;
			if(File.Exists(file)) {
				var old = File.ReadAllBytes(file);
				bom = old.Length >= 3 && old[0] == 0xEF && old[1] == 0xBB && old[2] == 0xBF;
				if(Encoding.UTF8.GetString(old).Contains("\r\n"))
					code = code.Replace("\n", "\r\n");
			}
			SafeFile.Write(file, new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(code)).ToArray());
		}
	}
}

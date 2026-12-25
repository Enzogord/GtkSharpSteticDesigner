using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteticDesigner.Core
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

	/// <summary>Проект на диске: gui.stetic, библиотеки контролов и каталог gtk-gui.</summary>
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

		public static SteticProject Open(string path)
		{
			string file = FindSteticFile(path);
			var document = SteticDocument.Load(file);
			var problems = new List<string>();
			var libraries = FindLibraries(file, document, problems);
			string gtk = FindGtk();
			var gtkFiles = new[] { "gtk-sharp", "gdk-sharp", "glib-sharp", "atk-sharp", "pango-sharp" }.Select(n => Path.Combine(gtk, n + ".dll"));
			return new SteticProject(file, document, new AssemblyTypeCatalog(gtkFiles, libraries, new string[0]), libraries, problems);
		}

		/// <summary>Открывает проект с готовым каталогом типов, без библиотек.</summary>
		public static SteticProject Open(string path, TypeCatalog catalog)
		{
			string file = FindSteticFile(path);
			return new SteticProject(file, SteticDocument.Load(file), catalog, new string[0], new string[0]);
		}

		public void Dispose() => (Catalog as IDisposable)?.Dispose();

		/// <summary>Принимает gui.stetic, каталог проекта или любой файл внутри проекта.</summary>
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
			throw new FileNotFoundException("Не найден gui.stetic для " + path);
		}

		public static List<string> FindLibraries(string file, SteticDocument document, List<string> problems)
		{
			var result = new List<string>();
			foreach(var element in SteticDocument.Children(document.Xml.DocumentElement, "import").SelectMany(i => SteticDocument.Children(i, "widget-library"))) {
				string name = element.GetAttribute("name");
				if(!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
					continue;
				string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), name.Replace('/', '\\')));
				if(!File.Exists(path)) {
					string other = FindOtherConfiguration(path);
					problems.Add(other == null ? "Не найдена библиотека " + path : "Вместо " + path + " взята " + other);
					path = other;
				}
				if(path != null && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
					result.Add(path);
			}
			return result;
		}

		/// <summary>bin\Debug может не быть, если проект собирают в другой конфигурации.</summary>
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
					throw new DirectoryNotFoundException("Не найден GTK# 2.12: " + result);
				return result;
			}
		}

		/// <summary>Вид, к которому относится файл: сам код из gtk-gui или вторая половина класса рядом с проектом.</summary>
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

		public ViewCheck Check(SteticView view)
		{
			var generated = ViewCodeGenerator.Generate(view.Element, Catalog);
			var result = Compare(view.Id, CodeFile(view.Id), generated.Code);
			result.Warnings = generated.Warnings;
			return result;
		}

		public ViewCheck CheckShared() => Compare(SharedFile, Path.Combine(Directory, SharedFile), SharedCodeGenerator.Generate(Document));

		public static ViewCheck Compare(string id, string file, string code)
		{
			var result = new ViewCheck { Id = id, Code = code, State = CodeState.Missing };
			if(File.Exists(file)) {
				result.Differences = CodeComparer.Differences(File.ReadAllText(file), code);
				result.State = result.Differences.Count == 0 ? CodeState.Same : CodeState.Different;
			}
			return result;
		}

		/// <summary>
		/// Записывает код вида. Файл, который отличается по смыслу, без согласия не трогает:
		/// в нём могут быть правки, сделанные руками.
		/// </summary>
		public bool Write(ViewCheck check, bool overwriteDifferent) => Write(Directory, check, overwriteDifferent);

		public static bool Write(string directory, ViewCheck check, bool overwriteDifferent)
		{
			if(check.State == CodeState.Different && !overwriteDifferent)
				return false;
			if(check.State == CodeState.Same)
				return true;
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
			return true;
		}
	}
}

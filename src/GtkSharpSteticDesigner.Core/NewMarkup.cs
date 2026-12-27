using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Starts the markup of a GTK# project that has no views yet, the way MonoDevelop did with the first view.</summary>
	public static class NewMarkup
	{
		private const string Empty = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<stetic-interface>\n  <configuration>\n    <images-root-path>..</images-root-path>\n"
			+ "    <target-gtk-version>2.12</target-gtk-version>\n  </configuration>\n  <import>\n    <widget-library name=\"gtk-sharp, Version=2.12.0.0, Culture=neutral, PublicKeyToken=35e10195dab3c99f\" />\n"
			+ "  </import>\n</stetic-interface>\n";

		/// <summary>The project file, if the path is a GTK# project or its folder and there is no markup in it, otherwise null.</summary>
		public static string FindCandidate(string path)
		{
			try {
				if(Directory.Exists(path)) {
					var files = Directory.GetFiles(path, "*.csproj");
					path = files.Length == 1 ? files[0] : null;
				}
				if(path == null || !path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
					return null;
				path = Path.GetFullPath(path);
				string folder = Path.GetDirectoryName(path);
				if(File.Exists(Path.Combine(folder, "gui.stetic")) || File.Exists(Path.Combine(folder, "gtk-gui", "gui.stetic")))
					return null;
				return References(Load(path), "gtk-sharp") ? path : null;
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is XmlException) {
				return null;
			}
		}

		private static XmlDocument Load(string file)
		{
			var document = new XmlDocument();
			document.Load(file);
			return document;
		}

		private static bool References(XmlDocument project, string assembly) => project.SelectNodes("//*").OfType<XmlElement>()
			.Any(e => e.LocalName == "Reference" && e.GetAttribute("Include").Split(',')[0].Trim().Equals(assembly, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// Writes gtk-gui/gui.stetic without views, generated.cs and their lines of the csproj. A project without Mono.Posix
		/// gets gettext turned off, or the code of translated strings would not compile. All or nothing.
		/// </summary>
		public static void Create(string projectFile)
		{
			if(FindCandidate(projectFile) != Path.GetFullPath(projectFile))
				throw new EditException("Not a GTK# project without views: " + projectFile);
			string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectFile)), "gtk-gui");
			string stetic = Path.Combine(folder, "gui.stetic"), code = Path.Combine(folder, SteticProject.SharedFile);
			if(File.Exists(code))
				throw new EditException("The file already exists: " + code);
			var old = File.ReadAllBytes(projectFile);
			var document = Load(projectFile);
			string newLine = Encoding.UTF8.GetString(old).Contains("\r\n") ? "\r\n" : "\n";
			var settings = document.SelectNodes("//*").OfType<XmlElement>().Any(e => e.LocalName == "GtkDesignInfo") || References(document, "Mono.Posix")
				? null : "<GtkDesignInfo generateGettext=\"False\" />";

			bool hadFolder = Directory.Exists(folder);
			var undo = new Stack<Action>();
			try {
				Directory.CreateDirectory(folder);
				if(!hadFolder)
					undo.Push(() => Directory.Delete(folder));
				File.WriteAllText(stetic, Empty.Replace("\n", newLine), new UTF8Encoding(false));
				undo.Push(() => File.Delete(stetic));
				var classes = new ProjectClasses(stetic);
				if(!Path.GetFullPath(classes.ProjectFile).Equals(Path.GetFullPath(projectFile), StringComparison.OrdinalIgnoreCase))
					throw new EditException("The folder of " + projectFile + " has other projects too");
				undo.Push(() => SafeFile.Write(projectFile, old));
				if(!classes.Includes("gtk-gui\\" + SteticProject.SharedFile)) {
					SafeFile.Write(projectFile, ProjectText.WithItems(projectFile, "None", new[] { "gtk-gui\\gui.stetic" }, items => items.Count - 1));
					SafeFile.Write(projectFile, ProjectText.WithItems(projectFile, "Compile", new[] { "gtk-gui\\" + SteticProject.SharedFile }, items => items.Count - 1));
				}
				if(settings != null)
					SafeFile.Write(projectFile, WithSettings(File.ReadAllBytes(projectFile), settings, newLine));
				var markup = SteticDocument.Load(stetic);
				string generated = SharedCodeGenerator.Generate(markup, DesignSettings.Read(stetic));
				File.WriteAllText(code, generated.Replace("\n", newLine), new UTF8Encoding(false));
				undo.Push(() => File.Delete(code));
			} catch {
				while(undo.Count > 0) {
					try {
						undo.Pop()();
					} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
						// The first error is reported
					}
				}
				throw;
			}
		}

		private static byte[] WithSettings(byte[] bytes, string settings, string newLine)
		{
			var file = new SourceFile(bytes);
			string text = file.Text;
			var place = new[] { @"</Properties>\s*</MonoDevelop>", "</MonoDevelop>", "</ProjectExtensions>", "</Project>" }.Select((pattern, i) => new { Match = Regex.Match(text, pattern), Level = i })
				.First(p => p.Match.Success);
			string block = settings;
			if(place.Level >= 1)
				block = "<Properties>" + block + "</Properties>";
			if(place.Level >= 2)
				block = "<MonoDevelop>" + block + "</MonoDevelop>";
			if(place.Level >= 3)
				block = "<ProjectExtensions>" + block + "</ProjectExtensions>";
			text = text.Insert(place.Match.Index, (place.Level >= 3 ? "  " : "") + block + newLine);
			new XmlDocument().LoadXml(text);
			bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
			return new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
		}
	}
}

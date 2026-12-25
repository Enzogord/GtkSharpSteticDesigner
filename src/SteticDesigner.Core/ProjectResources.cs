using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace SteticDesigner.Core
{
	/// <summary>A picture embedded into the project. The markup refers to it by its resource name.</summary>
	public sealed class ProjectImage
	{
		public string Name, File;
		/// <summary>The folder inside the project, empty for the project folder itself.</summary>
		public string Folder;
		public string Value => "resource:" + Name;
	}

	/// <summary>
	/// Embedded pictures of the project, read from its csproj. They are available before the project is built.
	/// Like MonoDevelop, adds a new picture to the project as an EmbeddedResource.
	/// </summary>
	public sealed class ProjectResources
	{
		private static readonly string[] formats = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico" };
		private readonly string rootNamespace;
		private readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		private ProjectResources(string projectFile)
		{
			ProjectFile = projectFile;
			var document = new XmlDocument();
			document.Load(projectFile);
			var nodes = document.SelectNodes("//*").OfType<XmlElement>().ToList();
			rootNamespace = nodes.FirstOrDefault(e => e.LocalName == "RootNamespace")?.InnerText ?? Path.GetFileNameWithoutExtension(projectFile).Replace(' ', '_');
			var images = new List<ProjectImage>();
			foreach(var item in nodes.Where(e => e.LocalName == "EmbeddedResource" && e.HasAttribute("Include"))) {
				string Metadata(string name) => item.HasAttribute(name) ? item.GetAttribute(name) : item.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == name)?.InnerText;
				string include = Unescape(item.GetAttribute("Include")).Replace('/', '\\');
				// Wildcards and MSBuild properties cannot be resolved here
				if(include.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || include.IndexOfAny("*?;:".ToCharArray()) >= 0 || include.Contains("$("))
					continue;
				string file = Path.GetFullPath(Path.Combine(Folder, include));
				string name = Metadata("LogicalName") ?? ResourceName(Metadata("Link") ?? include);
				if(name.Contains("$("))
					continue;
				names[file] = name;
				if(IsImage(file) && File.Exists(file))
					images.Add(new ProjectImage { Name = name, File = file, Folder = Relative(Path.GetDirectoryName(file)) ?? "" });
			}
			Images = images.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
		}

		public string ProjectFile { get; }
		public IReadOnlyList<ProjectImage> Images { get; }
		private string Folder => Path.GetDirectoryName(ProjectFile);

		/// <summary>The project next to the gtk-gui folder, null if there is none.</summary>
		public static string FindProjectFile(string steticFile)
		{
			string folder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(steticFile)));
			var files = folder == null ? new string[0] : Directory.GetFiles(folder, "*.csproj");
			return files.Length < 2 ? files.FirstOrDefault() : files.FirstOrDefault(f => File.ReadAllText(f).Contains("gui.stetic"));
		}

		public static ProjectResources Load(string steticFile) => FindProjectFile(steticFile) is string file ? new ProjectResources(file) : null;

		public static bool IsImage(string file) => formats.Contains(Path.GetExtension(file).ToLowerInvariant());

		/// <summary>A dialog filter for the supported pictures.</summary>
		public static string Filter => "Images|" + string.Join(";", formats.Select(f => "*" + f));

		/// <summary>
		/// Embeds a picture into the project and returns it. A file from outside the project is first copied into the given folder of the project.
		/// </summary>
		public ProjectImage Add(string file, string folder)
		{
			file = Path.GetFullPath(file);
			if(!IsImage(file))
				throw new EditException("Supported pictures: " + string.Join(", ", formats));
			string culture = Path.GetExtension(Path.GetFileNameWithoutExtension(file)).TrimStart('.');
			if(culture.Length > 0 && CultureInfo.GetCultures(CultureTypes.AllCultures).Any(c => c.Name.Equals(culture, StringComparison.OrdinalIgnoreCase)))
				throw new EditException("Rename the file: MSBuild takes \"." + culture + "\" in its name for a language and moves the picture to another assembly");
			string target = file;
			if(Relative(file) == null) {
				if(folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || folder.IndexOfAny("*?:".ToCharArray()) >= 0 || Relative(Path.Combine(Folder, folder)) == null)
					throw new EditException("The folder must be inside the project: " + folder);
				target = Path.GetFullPath(Path.Combine(Folder, folder, Path.GetFileName(file)));
				if(File.Exists(target) && !File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(file)))
					throw new EditException("The project already has another picture " + Relative(target));
			}
			string include = Relative(target);
			if(names.TryGetValue(target, out var existing) && File.Exists(target))
				return Image(existing, target);
			var project = names.ContainsKey(target) ? null : WithItem(include);
			bool copied = !File.Exists(target);
			if(copied) {
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(file, target);
			}
			try {
				if(project != null)
					SafeFile.Write(ProjectFile, project);
			} catch when(copied) {
				File.Delete(target);
				throw;
			}
			return Image(existing ?? ResourceName(include), target);
		}

		private ProjectImage Image(string name, string file) => new ProjectImage { Name = name, File = file, Folder = Relative(Path.GetDirectoryName(file)) ?? "" };

		/// <summary>The project text with one more line. The rest of the file is not touched, so the git history stays clean.</summary>
		private byte[] WithItem(string include)
		{
			var bytes = File.ReadAllBytes(ProjectFile);
			bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
			string text = new UTF8Encoding(false, true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
			string line = text.Contains("\r\n") ? "\r\n" : "\n";
			string item = "<EmbeddedResource Include=\"" + SecurityElement.Escape(Escape(include)) + "\" />";
			// Items inside comments must not be found, and the positions must stay the same
			string visible = Regex.Replace(text, "<!--.*?-->", m => new string(' ', m.Length), RegexOptions.Singleline);
			var items = Regex.Matches(visible, @"(?<indent>[ \t]*)<EmbeddedResource\s[^>]*?(?:/>|>.*?</EmbeddedResource\s*>)", RegexOptions.Singleline).Cast<Match>().ToList();
			string folder = Path.GetDirectoryName(include) + "\\";
			var after = items.LastOrDefault(m => Regex.IsMatch(m.Value, "^\\s*<EmbeddedResource\\s+Include=\"" + Regex.Escape(folder) + "[^\"\\\\]*\"")) ?? items.LastOrDefault();
			if(after != null) {
				text = text.Insert(after.Index + after.Length, line + after.Groups["indent"].Value + item);
			} else {
				int end = visible.LastIndexOf("</Project>", StringComparison.Ordinal);
				if(end < 0)
					throw new EditException("Could not find where to add the picture in " + ProjectFile);
				text = text.Insert(end, "  <ItemGroup>" + line + "    " + item + line + "  </ItemGroup>" + line);
			}
			new XmlDocument().LoadXml(text);
			return new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
		}

		private string Relative(string path)
		{
			string root = Folder.TrimEnd('\\') + "\\";
			path = Path.GetFullPath(path);
			return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path.Equals(Folder, StringComparison.OrdinalIgnoreCase) ? "" : null;
		}

		/// <summary>The name MSBuild gives to a resource: folder names become identifiers, the file name stays as it is.</summary>
		private string ResourceName(string path)
		{
			path = path.Replace('/', '\\');
			while(path.StartsWith("..\\") || path.StartsWith(".\\"))
				path = path.Substring(path.IndexOf('\\') + 1);
			var parts = path.Split('\\');
			return string.Join(".", new[] { rootNamespace }.Where(n => n.Length > 0)
				.Concat(parts.Take(parts.Length - 1).Select(f => string.Join(".", f.Split('.').Select(Identifier)))).Concat(new[] { parts.Last() }));
		}

		private static string Identifier(string name)
		{
			if(name.Length == 0)
				return name;
			string result = Regex.Replace(name, @"[^\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Cf}\p{Pc}]", "_");
			if(!Regex.IsMatch(name, @"^[\p{L}\p{Nl}\p{Pc}]") && result[0] != '_')
				result = "_" + result;
			return result == "_" ? "__" : result;
		}

		private static string Escape(string text) => Regex.Replace(text, @"[%$@;'()*?]", m => "%" + ((int)m.Value[0]).ToString("x2"));
		private static string Unescape(string text) => Regex.Replace(text, "%([0-9a-fA-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
	}
}

using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.CSharp;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The kinds of views MonoDevelop could create.</summary>
	public enum ViewKind { Widget, Dialog, Window }

	/// <summary>What the project knows about its classes. Read from its csproj.</summary>
	public sealed class ProjectClasses
	{
		private readonly List<string> includes = new List<string>();
		private readonly List<Regex> patterns = new List<Regex>();
		private readonly bool includesAll;

		public ProjectClasses(string steticFile)
		{
			SteticFile = Path.GetFullPath(steticFile);
			ProjectFile = ProjectResources.FindProjectFile(steticFile) ?? throw new EditException("There is no csproj file next to the gtk-gui folder");
			var document = new XmlDocument();
			document.Load(ProjectFile);
			var nodes = document.SelectNodes("//*").OfType<XmlElement>().ToList();
			string space = nodes.FirstOrDefault(e => e.LocalName == "RootNamespace")?.InnerText.Trim();
			RootNamespace = space == null || space.Contains("$(") ? ProjectText.NamespaceOf(Path.GetFileNameWithoutExtension(ProjectFile)) : space;
			bool IsOff(string property) => nodes.Any(e => e.LocalName == property && e.InnerText.Trim().Equals("false", StringComparison.OrdinalIgnoreCase));
			includesAll = (document.DocumentElement.HasAttribute("Sdk") || nodes.Any(e => e.LocalName == "Sdk" || e.LocalName == "Import" && e.HasAttribute("Sdk"))) && !IsOff("EnableDefaultItems") && !IsOff("EnableDefaultCompileItems");
			foreach(var part in nodes.Where(e => e.LocalName == "Compile" && e.HasAttribute("Include")).SelectMany(e => e.GetAttribute("Include").Split(';'))) {
				string include = part.Trim().Replace('/', '\\');
				if(ProjectText.IsPattern(include))
					patterns.Add(ProjectText.Pattern(include));
				else if(include.Length > 0 && !include.Contains("$("))
					includes.Add(ProjectText.Unescape(include));
			}
			Folders = includes.Select(ProjectText.FolderOf).Where(f => f.Length > 0 && !IsGenerated(f) && !f.StartsWith("..") && !Path.IsPathRooted(f)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
		}

		public string SteticFile { get; }
		public string ProjectFile { get; }
		public string RootNamespace { get; }
		public string Folder => Path.GetDirectoryName(ProjectFile);
		/// <summary>Folders that have classes, relative to the project.</summary>
		public IReadOnlyList<string> Folders { get; }

		private static bool IsGenerated(string folder) => folder.Equals("gtk-gui", StringComparison.OrdinalIgnoreCase) || folder.StartsWith("gtk-gui\\", StringComparison.OrdinalIgnoreCase);

		/// <summary>The compiler gets the file already.</summary>
		internal bool Includes(string file) => includesAll || includes.Contains(file, StringComparer.OrdinalIgnoreCase) || patterns.Any(p => p.IsMatch(file));

		public string NamespaceOf(string folder) =>
			string.Join(".", new[] { RootNamespace }.Concat(folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Select(ProjectText.NamespaceOf)).Where(p => p.Length > 0));

		/// <summary>The folder of the class of a view, null if the class is not found.</summary>
		public string FolderOf(string view)
		{
			string name = view.Substring(view.LastIndexOf('.') + 1) + ".cs", space = view.Substring(0, Math.Max(0, view.LastIndexOf('.')));
			var found = includes.Where(i => Path.GetFileName(i).Equals(name, StringComparison.OrdinalIgnoreCase)).Select(ProjectText.FolderOf).Where(f => !IsGenerated(f)).ToList();
			return found.FirstOrDefault(f => NamespaceOf(f) == space) ?? (found.Count == 1 ? found[0] : null);
		}

		/// <summary>New classes go next to the classes of the same folder, and a class is not separated from its generated half.</summary>
		internal static int PlaceAfter(IReadOnlyList<string> items, string folder)
		{
			int place = items.ToList().FindLastIndex(i => ProjectText.FolderOf(i).Equals(folder, StringComparison.OrdinalIgnoreCase));
			if(place < 0)
				return items.Count - 1;
			string name = Path.GetFileName(items[place]);
			return place + 1 < items.Count && IsGenerated(ProjectText.FolderOf(items[place + 1])) && items[place + 1].EndsWith("." + name, StringComparison.OrdinalIgnoreCase) ? place + 1 : place;
		}

		internal bool HasNamespace(string name) => Folders.Select(NamespaceOf).Any(n => (n + ".").StartsWith(name + ".", StringComparison.Ordinal));
	}

	/// <summary>A view that is not there yet: its markup, its class and its place in the project, like "New File" of MonoDevelop.</summary>
	public sealed class NewView
	{
		private readonly ProjectClasses project;

		public NewView(ProjectClasses project, ViewKind kind, string name, string folder, string space)
		{
			this.project = project;
			Kind = kind;
			Name = (name ?? "").Trim();
			Folder = string.Join("\\", (folder ?? "").Trim().Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()));
			Namespace = (space ?? "").Trim();
		}

		public ViewKind Kind { get; }
		public string Name { get; }
		public string Folder { get; }
		public string Namespace { get; }
		public string Id => Namespace.Length > 0 ? Namespace + "." + Name : Name;
		/// <summary>The files relative to the project.</summary>
		public string ClassInclude => (Folder.Length > 0 ? Folder + "\\" : "") + Name + ".cs";
		public string CodeInclude => "gtk-gui\\" + Id + ".cs";
		public string ClassFile => Path.Combine(project.Folder, ClassInclude);
		public string CodeFile => Path.Combine(Path.GetDirectoryName(project.SteticFile), Id + ".cs");

		public string Markup => MarkupOf(Kind, Id, Name);

		public static string MarkupOf(ViewKind kind, string id, string name)
		{
			using(var stream = new StreamReader(typeof(NewView).Assembly.GetManifestResourceStream("New" + kind)))
				return stream.ReadToEnd().Replace("\r\n", "\n").Replace("{id}", id).Replace("{name}", name);
		}

		/// <summary>The half of the class that is written by hand.</summary>
		public string ClassText
		{
			get {
				string type = Kind == ViewKind.Widget ? "Bin" : Kind.ToString();
				// Inside My.Gtk.Views, or next to a namespace My.Gtk, the name Gtk means another namespace
				var parts = Namespace.Split('.');
				string gtk = Enumerable.Range(1, parts.Length).Select(n => string.Join(".", parts.Take(n))).Any(n => (Namespace + ".").StartsWith(n + ".Gtk.", StringComparison.Ordinal) || project.HasNamespace(n + ".Gtk")) ? "global::Gtk." : "Gtk.";
				var lines = new List<string>();
				if(Kind == ViewKind.Widget)
					lines.Add("[" + (parts.Contains("System") ? "global::" : "") + "System.ComponentModel.ToolboxItem(true)]");
				lines.AddRange(new[] { "public partial class " + Name + " : " + gtk + type, "{",
					"\tpublic " + Name + "()" + (Kind == ViewKind.Window ? " : base(" + gtk + "WindowType.Toplevel)" : ""), "\t{", "\t\tBuild();", "\t}", "}" });
				if(Namespace.Length > 0)
					lines = new[] { "namespace " + Namespace, "{" }.Concat(lines.Select(l => "\t" + l)).Concat(new[] { "}" }).ToList();
				return string.Concat(lines.Select(l => l + "\n"));
			}
		}

		/// <summary>Why the view cannot be created, null if it can. The document is the current markup of the project.</summary>
		public string FindProblem(SteticDocument document)
		{
			using(var compiler = new CSharpCodeProvider()) {
				bool IsName(string name) => CodeGenerator.IsValidLanguageIndependentIdentifier(name) && compiler.IsValidIdentifier(name);
				if(Name.Length == 0)
					return "Enter the name of the class";
				if(!IsName(Name))
					return Name + " cannot be a name of a class";
				if(Namespace.Length > 0 && !Namespace.Split('.').All(IsName))
					return Namespace + " cannot be a namespace";
			}
			if(Folder.IndexOfAny(Path.GetInvalidPathChars().Concat("*?:\"<>|").ToArray()) >= 0 || Folder.Split('\\').Any(p => p.Length > 0 && p.Trim('.').Length == 0))
				return "The folder must be inside the project";
			if((Folder + "\\").StartsWith("gtk-gui\\", StringComparison.OrdinalIgnoreCase))
				return "The gtk-gui folder is for generated code";
			// Names of files do not depend on the case of letters
			if(document.Views.Any(v => v.Id.Equals(Id, StringComparison.OrdinalIgnoreCase)) || document.SharedGroups.Any(g => g.GetAttribute("name").Equals(Id, StringComparison.OrdinalIgnoreCase)))
				return "The project already has " + Id;
			return new[] { ClassFile, CodeFile }.Where(File.Exists).Select(f => "The file already exists: " + f).FirstOrDefault();
		}

		/// <summary>
		/// Writes the class, its generated half, the csproj and at last gui.stetic. If something fails, the project is left as it was.
		/// Returns the generated code.
		/// </summary>
		public string Create(TypeCatalog catalog)
		{
			var document = SteticDocument.Load(project.SteticFile);
			string problem = FindProblem(document);
			if(problem != null)
				throw new EditException(problem);
			var markup = document.SavedBytesWith(Markup);
			string code = ViewCodeGenerator.Generate(SteticDocument.Parse(markup).FindView(Id).Element, catalog).Code;
			var old = File.ReadAllBytes(project.ProjectFile);
			var added = new[] { ClassInclude, CodeInclude }.Where(i => !project.Includes(i)).ToList();
			var items = added.Count == 0 ? null : ProjectText.WithItems(project.ProjectFile, "Compile", added, all => ProjectClasses.PlaceAfter(all, Folder));
			string classText = Encoding.UTF8.GetString(old).Contains("\r\n") ? ClassText.Replace("\n", "\r\n") : ClassText;

			// The first widget or the first stock icon of a project needs a helper class in generated.cs
			string shared = Path.Combine(Path.GetDirectoryName(project.SteticFile), SteticProject.SharedFile);
			string sharedCode = SharedCodeGenerator.Generate(SteticDocument.Parse(markup), catalog.Settings);
			byte[] oldShared = File.Exists(shared) && SharedCodeGenerator.Generate(document, catalog.Settings) != sharedCode ? File.ReadAllBytes(shared) : null;
			if(oldShared != null && Encoding.UTF8.GetString(oldShared).Contains("\r\n"))
				sharedCode = sharedCode.Replace("\n", "\r\n");

			var undo = new Stack<Action>();
			try {
				var missing = new Stack<string>();
				for(string folder = Path.GetDirectoryName(ClassFile); !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
					missing.Push(folder);
				foreach(var folder in missing) {
					Directory.CreateDirectory(folder);
					undo.Push(() => Directory.Delete(folder));
				}
				void Write(string file, byte[] content)
				{
					SafeFile.Write(file, content);
					undo.Push(() => File.Delete(file));
				}
				Write(ClassFile, new UTF8Encoding(false).GetBytes(classText));
				Write(CodeFile, new UTF8Encoding(false).GetBytes(code));
				if(items != null) {
					SafeFile.Write(project.ProjectFile, items);
					undo.Push(() => SafeFile.Write(project.ProjectFile, old));
				}
				if(oldShared != null) {
					SafeFile.Write(shared, new UTF8Encoding(false).GetBytes(sharedCode));
					undo.Push(() => SafeFile.Write(shared, oldShared));
				}
				SafeFile.Write(project.SteticFile, markup);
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
			return code;
		}
	}
}

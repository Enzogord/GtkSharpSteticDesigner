using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>A project of the solution.</summary>
	public sealed class SolutionProject
	{
		private readonly List<string> outputFolders = new List<string>();

		internal SolutionProject(string name, string file)
		{
			Name = name;
			File = file;
			string assembly = null;
			var references = new List<string>();
			if(System.IO.File.Exists(file)) {
				var xml = new XmlDocument();
				xml.Load(file);
				var nodes = xml.GetElementsByTagName("*").OfType<XmlElement>().ToList();
				assembly = nodes.FirstOrDefault(n => n.LocalName == "AssemblyName" && !n.InnerText.Contains("$("))?.InnerText.Trim();
				foreach(var reference in nodes.Where(n => n.LocalName == "ProjectReference" && Usable(n.GetAttribute("Include"))))
					references.Add(FullPath(reference.GetAttribute("Include")));
				foreach(var output in nodes.Where(n => n.LocalName == "OutputPath" && Usable(n.InnerText)))
					outputFolders.Add(FullPath(output.InnerText.Trim()));
				UsesGtk = nodes.Any(n => (n.LocalName == "Reference" || n.LocalName == "PackageReference") && Regex.IsMatch(n.GetAttribute("Include"), @"^gtk-sharp\b|^GtkSharp\b", RegexOptions.IgnoreCase));
				string stetic = Path.Combine(Folder, "gtk-gui", "gui.stetic");
				SteticFile = System.IO.File.Exists(stetic) ? stetic : null;
			}
			AssemblyName = assembly ?? Path.GetFileNameWithoutExtension(file);
			References = references;
		}

		public string Name { get; }
		public string File { get; }
		public string Folder => Path.GetDirectoryName(File);
		public string AssemblyName { get; }
		/// <summary>Null if the project has no Stetic markup.</summary>
		public string SteticFile { get; }
		public bool UsesGtk { get; }
		public IReadOnlyList<string> References { get; }
		internal IReadOnlyList<string> OutputFolders => outputFolders;
		/// <summary>The name of the git submodule the project is in, empty if it is in the repository of the solution.</summary>
		public string Submodule { get; internal set; } = "";

		private static bool Usable(string path) => path.Trim().Length > 0 && !path.Contains("$(") && path.IndexOfAny("*?;".ToCharArray()) < 0;
		private string FullPath(string path) => Path.GetFullPath(Path.Combine(Folder, path.Replace('/', '\\').TrimEnd('\\')));

		/// <summary>
		/// The library built last. A solution may build some projects in Debug and others in Release, so the configuration
		/// cannot be guessed from its name. Null if the project is not built.
		/// </summary>
		public string FindOutput()
		{
			var folders = new List<string>(outputFolders);
			string bin = Path.Combine(Folder, "bin");
			if(Directory.Exists(bin))
				foreach(var folder in Directory.GetDirectories(bin))
					folders.AddRange(new[] { folder }.Concat(Directory.GetDirectories(folder)));
			return folders.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(f => new[] { ".dll", ".exe" }.Select(e => Path.Combine(f, AssemblyName + e))).Where(System.IO.File.Exists)
				.OrderByDescending(System.IO.File.GetLastWriteTimeUtc).FirstOrDefault();
		}

		public override string ToString() => Name;
	}

	/// <summary>The projects of a .sln file and the way they depend on each other.</summary>
	public sealed class SteticSolution
	{
		private readonly Dictionary<string, SolutionProject> byFile = new Dictionary<string, SolutionProject>(StringComparer.OrdinalIgnoreCase);
		private readonly Dictionary<string, SolutionProject> byAssembly = new Dictionary<string, SolutionProject>(StringComparer.OrdinalIgnoreCase);

		private SteticSolution(string file)
		{
			File = file;
			string folder = Path.GetDirectoryName(file), root = Repository(folder);
			foreach(Match match in Regex.Matches(System.IO.File.ReadAllText(file), "^\\s*Project\\(\"[^\"]*\"\\)\\s*=\\s*\"([^\"]*)\",\\s*\"([^\"]*\\.csproj)\"", RegexOptions.Multiline | RegexOptions.IgnoreCase)) {
				string path = Path.GetFullPath(Path.Combine(folder, match.Groups[2].Value));
				if(byFile.ContainsKey(path))
					continue;
				var project = new SolutionProject(match.Groups[1].Value, path);
				string repository = Repository(project.Folder);
				if(repository != null && !repository.Equals(root, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(Path.Combine(repository, ".git")))
					project.Submodule = Path.GetFileName(repository);
				byFile.Add(path, project);
				byAssembly[project.AssemblyName] = project;
			}
			var ordered = new List<SolutionProject>();
			var seen = new HashSet<SolutionProject>();
			void Visit(SolutionProject project)
			{
				if(!seen.Add(project))
					return;
				foreach(var reference in References(project))
					Visit(reference);
				ordered.Add(project);
			}
			foreach(var project in byFile.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
				Visit(project);
			Projects = ordered.Where(p => p.SteticFile != null).ToList();
			if(Projects.Count == 0)
				throw new InvalidDataException("The solution has no projects with gui.stetic: " + file);
		}

		public string File { get; }
		/// <summary>The solution and all its projects.</summary>
		public IReadOnlyList<string> Files => new[] { File }.Concat(byFile.Keys).ToList();
		/// <summary>Everything the designer takes from the project files. Other changes in them do not matter.</summary>
		public string Fingerprint => string.Join("\n", byFile.Values.OrderBy(p => p.File, StringComparer.OrdinalIgnoreCase)
			.Select(p => string.Join("|", new[] { p.Name, p.File, p.AssemblyName, p.UsesGtk.ToString(), p.SteticFile }.Concat(p.References).Concat(p.OutputFolders))));

		/// <summary>Projects with Stetic markup. A project comes after all projects it depends on.</summary>
		public IReadOnlyList<SolutionProject> Projects { get; }

		public static bool IsSolution(string path) => path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(path);
		public static SteticSolution Load(string path) => new SteticSolution(Path.GetFullPath(path));

		private IEnumerable<SolutionProject> References(SolutionProject project) => project.References.Where(byFile.ContainsKey).Select(r => byFile[r]);

		private static string Repository(string folder)
		{
			for(; folder != null; folder = Path.GetDirectoryName(folder))
				if(Directory.Exists(Path.Combine(folder, ".git")) || System.IO.File.Exists(Path.Combine(folder, ".git")))
					return folder;
			return null;
		}

		/// <summary>All projects, also those without Stetic markup.</summary>
		public IReadOnlyCollection<SolutionProject> AllProjects => byFile.Values;

		public SolutionProject FindProject(string steticFile) => Projects.FirstOrDefault(p => p.SteticFile.Equals(steticFile, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// The control libraries of a project. The list in gui.stetic may hold outdated paths, so a library that is built
		/// in the solution is taken from its project, and referenced projects missing from the list are added, as MonoDevelop did.
		/// </summary>
		public List<string> FindLibraries(string steticFile, SteticDocument document, List<string> problems) => FindLibraries(steticFile, SteticProject.ListedLibraries(steticFile, document), problems);

		public List<string> FindLibraries(string steticFile, IEnumerable<string> listedLibraries, List<string> problems)
		{
			var result = new List<string>();
			void Add(string path)
			{
				if(path != null && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
					result.Add(path);
			}
			foreach(var listed in listedLibraries) {
				if(byAssembly.TryGetValue(Path.GetFileNameWithoutExtension(listed), out var library)) {
					string output = library.FindOutput();
					if(output == null)
						problems.Add("The project is not built: " + library.Name);
					Add(output);
				} else {
					Add(SteticProject.FindLibrary(listed, problems));
				}
			}
			var project = FindProject(steticFile);
			foreach(var reference in project == null ? new SolutionProject[0] : References(project).Where(r => r.UsesGtk)) {
				string output = reference.FindOutput();
				if(output == null && !problems.Contains("The project is not built: " + reference.Name))
					problems.Add("The project is not built: " + reference.Name);
				Add(output);
			}
			return result;
		}
	}
}

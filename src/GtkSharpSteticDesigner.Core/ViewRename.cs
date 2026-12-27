using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CSharp;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// A new name for a view everywhere: its markup and the views that contain it, all parts of the class, the code that uses it, the files and their items in the projects.
	/// </summary>
	public sealed class ViewRename
	{
		private readonly SteticSolution solution;
		private readonly IReadOnlyList<string> steticFiles;
		private readonly string steticFile;

		/// <summary>The markup of all opened projects is searched. The solution is null if a single project is open.</summary>
		public ViewRename(SteticSolution solution, IReadOnlyList<string> steticFiles, string steticFile, string id, string name, string space = null)
		{
			Id = id;
			Namespace = (space ?? OldNamespace).Trim();
			this.solution = solution;
			this.steticFiles = steticFiles;
			this.steticFile = steticFile;
			Name = (name ?? "").Trim();
		}

		public string Id { get; }
		public string Name { get; }
		public string Namespace { get; }
		private string OldName => Id.Substring(Id.LastIndexOf('.') + 1);
		private string OldNamespace => Id.Substring(0, Math.Max(0, Id.LastIndexOf('.')));
		private bool Moves => Namespace != OldNamespace;
		public string NewId => Namespace.Length > 0 ? Namespace + "." + Name : Name;

		/// <summary>Why the name is not suitable, null if it is. The document is the current markup of the project.</summary>
		public string FindProblem(SteticDocument document)
		{
			if(Name.Length == 0)
				return "Enter the new name of the class";
			using(var compiler = new CSharpCodeProvider())
			{
				bool IsName(string name) => CodeGenerator.IsValidLanguageIndependentIdentifier(name) && compiler.IsValidIdentifier(name);
				if(!IsName(Name))
					return Name + " cannot be a name of a class";
				if(Moves && (Namespace.Length == 0 || !Namespace.Split('.').All(IsName)))
					return Namespace.Length == 0 ? "Enter the namespace" : Namespace + " cannot be a namespace";
			}
			if(Moves && Name != OldName)
				return "Change either the name or the namespace at a time";
			if(NewId == Id)
				return "Enter another name";
			if(document.Views.Any(v => v.Id != Id && v.Id.Equals(NewId, StringComparison.OrdinalIgnoreCase)) || document.SharedGroups.Any(g => g.GetAttribute("name").Equals(NewId, StringComparison.OrdinalIgnoreCase)))
				return "The project already has " + NewId;
			string file = Path.Combine(Path.GetDirectoryName(steticFile), NewId + ".cs");
			return File.Exists(file) && !NewId.Equals(Id, StringComparison.OrdinalIgnoreCase) ? "The file already exists: " + file : null;
		}

		/// <summary>Finds everything that has to change. Only reads.</summary>
		public async Task<ChangeSet> FindAsync(CodeRenamer renamer, CancellationToken cancel = default)
		{
			var changes = new ChangeSet();
			var request = await Task.Run(() => CodeScope.For(solution, steticFile, Id, OldName));
			if(Moves)
				request.NewNamespace = Namespace;
			else
				request.NewName = Name;
			var found = await renamer.FindAsync(request, cancel);
			if(found.Problem.Length > 0)
				throw new EditException(found.Problem);
			await Task.Run(() => {
				string codeFile = Path.Combine(Path.GetDirectoryName(steticFile), Id + ".cs");
				changes.Add(found, path => false);
				changes.NewErrors = found.NewErrors;
				if(found.ViewModel.Length > 0)
					changes.Warnings.Add("There is a view model with a matching name, " + found.ViewModel + ". If the program finds views for view models by their names, the view model has to be renamed too, or the view will not be found.");
				foreach(var file in steticFiles) {
					var edits = SteticDocument.RenameView(SourceFile.Read(file).Text, file == steticFile, Id, NewId);
					if(edits.Count > 0)
						changes.File(file).Add(edits);
				}
				// The generated half has the full name in a text and in a comment, and they follow the markup
				if(File.Exists(codeFile)) {
					var code = changes.File(codeFile);
					code.Options.Clear();
					// Other texts, for example the title of a window, may be the same as the name of the class
					code.Add(Regex.Matches(code.OldText, @"(?<=\bthis\.Name = "")" + Regex.Escape(Id) + @"(?="")|(?<=// (?:Widget|Container child) )" + Regex.Escape(Id) + @"(?!\w)").Cast<Match>()
						.Select(m => new CodeEdit { Start = m.Index, Old = m.Value, New = NewId }));
				}
				RenameFiles(changes, request, found, codeFile);
				if(solution?.FindProject(steticFile)?.Submodule is string submodule && submodule.Length > 0)
					changes.Warnings.Add("The view is in the submodule " + submodule + ". Other solutions that use it have to be changed separately.");
				if(changes.Files.Any(f => !f.Path.Equals(f.NewPath, StringComparison.OrdinalIgnoreCase) && File.Exists(f.NewPath)))
					throw new EditException("The file already exists: " + changes.Files.First(f => !f.Path.Equals(f.NewPath, StringComparison.OrdinalIgnoreCase) && File.Exists(f.NewPath)).NewPath);
			}, cancel);
			return changes;
		}

		private void RenameFiles(ChangeSet changes, CodeRenameRequest request, CodeRenameResult found, string codeFile)
		{
			var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if(File.Exists(codeFile))
				moved[Path.GetFullPath(codeFile)] = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(codeFile)), NewId + ".cs");
			// OrderView.cs and OrderView.Something.cs. A file with another name keeps it
			foreach(var file in found.Files.Where(f => f.IsDeclaration && !moved.ContainsKey(f.Path))) {
				string name = Path.GetFileName(file.Path);
				if(name.StartsWith(OldName + ".", StringComparison.OrdinalIgnoreCase))
					moved[file.Path] = Path.Combine(Path.GetDirectoryName(file.Path), Name + name.Substring(OldName.Length));
			}
			foreach(var file in moved.Where(m => m.Key == m.Value).Select(m => m.Key).ToList())
				moved.Remove(file);
			foreach(var file in moved)
				changes.File(file.Key).NewPath = file.Value;
			// The same file may be linked to other projects
			foreach(var project in request.Projects) {
				string folder = Path.GetDirectoryName(project.File) + "\\";
				var items = moved.Where(m => project.Files.Contains(m.Key, StringComparer.OrdinalIgnoreCase) || m.Key == Path.GetFullPath(codeFile)).ToDictionary(m => m.Key, m => m.Value, StringComparer.OrdinalIgnoreCase);
				var edits = ProjectText.RenameItems(SourceFile.Read(project.File).Text, items, folder);
				if(edits.Count > 0)
					changes.File(project.File).Add(edits);
			}
		}
	}

	/// <summary>What stands in the way of deleting a view and what deleting it changes.</summary>
	public sealed class ViewDeletion
	{
		/// <summary>Views that contain it and places of the code that use it. With them nothing may be deleted.</summary>
		public List<string> Usages { get; } = new List<string>();
		public ChangeSet Changes { get; } = new ChangeSet();

		/// <summary>Finds what has to be deleted. Only reads. The documents are the current markup of the opened projects by their files.</summary>
		public static async Task<ViewDeletion> FindAsync(CodeRenamer renamer, SteticSolution solution, IReadOnlyDictionary<string, SteticDocument> documents, string steticFile, string id, CancellationToken cancel = default)
		{
			var result = new ViewDeletion();
			foreach(var pair in documents)
				result.Usages.AddRange(pair.Value.Views.Where(v => !(pair.Key == steticFile && v.Id == id) && Markup.Widgets(v.Element).Any(w => w.Class() == id))
					.Select(v => "The view " + v.Id + " contains it"));
			var request = await Task.Run(() => CodeScope.For(solution, steticFile, id, id.Substring(id.LastIndexOf('.') + 1)));
			request.IsDelete = true;
			var found = await renamer.FindAsync(request, cancel);
			if(found.Problem.Length > 0)
				throw new EditException(found.Problem);
			await Task.Run(() => {
				result.Usages.AddRange(found.Usages.Select(u => Path.GetFileName(u.Path) + ":" + u.Line + "  " + u.Text));
				var removed = new HashSet<string>(found.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
				string codeFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(steticFile), id + ".cs"));
				if(File.Exists(codeFile))
					removed.Add(codeFile);
				foreach(var file in removed)
					result.Changes.File(file).IsDeleted = true;
				foreach(var project in request.Projects) {
					var edits = ProjectText.RemoveItems(SourceFile.Read(project.File).Text, removed, Path.GetDirectoryName(project.File) + "\\");
					if(edits.Count > 0)
						result.Changes.File(project.File).Add(edits);
				}
				result.Changes.File(steticFile).Add(new[] { SteticDocument.RemoveView(SourceFile.Read(steticFile).Text, id) });
				if(found.ViewModel.Length > 0)
					result.Changes.Warnings.Add("There is a view model with a matching name: " + found.ViewModel);
				result.Changes.Warnings.AddRange(found.Mentions.Take(5).Select(m => "The name is in a text in " + Path.GetFileName(m.Path)));
			}, cancel);
			return result;
		}
	}

	/// <summary>New names of elements and event handlers of a view in the code written by hand.</summary>
	public static class MemberRename
	{
		/// <summary>The code written by hand has at least one of the names next to the class. The compiler is not needed to tell that.</summary>
		public static bool IsUsed(string steticFile, string id, IEnumerable<string> names)
		{
			string project = ProjectResources.FindProjectFile(steticFile), codeFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(steticFile), id + ".cs"));
			if(project == null)
				return false;
			var type = new Regex(@"\bclass\s+" + Regex.Escape(id.Substring(id.LastIndexOf('.') + 1)) + @"\b");
			var pattern = new Regex(@"(?<!\w)(?:" + string.Join("|", names.Select(Regex.Escape)) + @")(?!\w)");
			return new CodeProject(project).Files.Where(f => !f.Equals(codeFile, StringComparison.OrdinalIgnoreCase)).AsParallel().Select(f => SourceFile.Read(f).Text).Any(t => type.IsMatch(t) && pattern.IsMatch(t));
		}

		/// <summary>The generated file is left out: it is written from the markup.</summary>
		public static async Task<ChangeSet> FindAsync(CodeRenamer renamer, SteticSolution solution, string steticFile, string id, IReadOnlyList<KeyValuePair<string, string>> members, CancellationToken cancel = default)
		{
			var changes = new ChangeSet();
			var request = await Task.Run(() => CodeScope.For(solution, steticFile, id, null));
			request.Members.AddRange(members);
			var found = await renamer.FindAsync(request, cancel);
			if(found.Problem.Length > 0)
				throw new EditException(found.Problem);
			string codeFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(steticFile), id + ".cs"));
			await Task.Run(() => changes.Add(found, path => path.Equals(codeFile, StringComparison.OrdinalIgnoreCase)));
			changes.NewErrors = found.NewErrors;
			return changes;
		}
	}

	/// <summary>Chooses the projects whose code the compiler has to read.</summary>
	internal static class CodeScope
	{
		/// <summary>
		/// For a class: its project and all projects that depend on it and have the word, with what is between them. For members of a class (no word) only its project.
		/// </summary>
		public static CodeRenameRequest For(SteticSolution solution, string steticFile, string type, string word)
		{
			string home = solution?.FindProject(steticFile)?.File ?? ProjectResources.FindProjectFile(steticFile) ?? throw new EditException("There is no csproj file next to the gtk-gui folder");
			var request = new CodeRenameRequest { Type = type };
			var all = solution == null || word == null ? new List<CodeProject> { new CodeProject(home) }
				: solution.AllProjects.Where(p => File.Exists(p.File)).AsParallel().Select(p => new CodeProject(p.File)).ToList();
			var byFile = all.ToDictionary(p => p.File, StringComparer.OrdinalIgnoreCase);
			var first = byFile[Path.GetFullPath(home)];
			// Projects that depend on the project of the class, directly or through others
			var dependent = new HashSet<CodeProject> { first };
			for(int count = 0; count != dependent.Count;) {
				count = dependent.Count;
				dependent.UnionWith(all.Where(p => p.References.Any(r => byFile.TryGetValue(r, out var other) && dependent.Contains(other))).ToList());
			}
			var needed = new HashSet<CodeProject> { first };
			if(word != null) {
				var pattern = new Regex(@"(?<!\w)" + Regex.Escape(word) + @"(?!\w)");
				var pending = new Stack<CodeProject>(dependent.AsParallel().Where(p => p.Files.Any(f => pattern.IsMatch(SourceFile.Read(f).Text))).ToList());
				while(pending.Count > 0) {
					var project = pending.Pop();
					needed.Add(project);
					foreach(var reference in project.References)
						if(byFile.TryGetValue(reference, out var other) && dependent.Contains(other) && needed.Add(other))
							pending.Push(other);
				}
			}
			request.Projects.Add(first);
			request.Projects.AddRange(needed.Where(p => p != first).OrderBy(p => p.File, StringComparer.OrdinalIgnoreCase));
			request.OtherFiles.AddRange(all.Where(p => !needed.Contains(p)).SelectMany(p => p.Files).Distinct(StringComparer.OrdinalIgnoreCase));
			// The program that uses everything has the most libraries next to it, so the outputs of the last projects are useful too
			request.Libraries.AddRange(request.Projects.Select(p => new SolutionProject(p.AssemblyName, p.File).FindOutput()).Where(o => o != null).Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase));
			request.Libraries.AddRange(request.Projects.SelectMany(p => p.Libraries).Distinct(StringComparer.OrdinalIgnoreCase));
			string gtk = SteticProject.FindGtk();
			request.Libraries.Add(gtk);
			request.Libraries.AddRange(new[] { "Mono.Cairo", "Mono.Posix" }.Select(n => Path.Combine(Path.GetDirectoryName(gtk), n)).Where(Directory.Exists));
			return request;
		}
	}
}

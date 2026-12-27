using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Rename
{
	/// <summary>Renames in memory with the compiler of .NET and tells what has changed.</summary>
	internal sealed class Renaming
	{
		private readonly CodeRenameRequest request;
		private readonly CodeRenameResult result = new CodeRenameResult();
		private readonly ConcurrentDictionary<string, SourceFile> files = new ConcurrentDictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);
		private readonly Dictionary<string, ProjectId> projects = new Dictionary<string, ProjectId>(StringComparer.OrdinalIgnoreCase);

		public Renaming(CodeRenameRequest request) => this.request = request;

		private string ShortName => request.Type.Substring(request.Type.LastIndexOf('.') + 1);
		private string Namespace => request.Type.Substring(0, Math.Max(0, request.Type.LastIndexOf('.')));

		public async Task<CodeRenameResult> RunAsync()
		{
			var solution = Load();
			var home = projects[request.Projects[0].File];
			var type = await FindTypeAsync(solution, home, request.Type);
			if(type == null || !type.Locations.Any(l => l.IsInSource)) {
				result.Problem = "The class " + request.Type + " was not found in the code of " + Path.GetFileNameWithoutExtension(request.Projects[0].File);
				return result;
			}
			if(request.Handlers.Count > 0) {
				await FindHandlersAsync(solution, home, type);
				return result;
			}
			var declared = new HashSet<string>(type.DeclaringSyntaxReferences.Select(r => r.SyntaxTree.FilePath), StringComparer.OrdinalIgnoreCase);
			if(request.IsDelete) {
				await FindUsagesAsync(solution, type, declared);
				return result;
			}
			if(request.NewNamespace.Length > 0) {
				await MoveAsync(solution, home, type, declared);
				return result;
			}
			// The errors of the present code do not depend on the names, so they are found meanwhile
			var known = FindErrorsAsync(solution);
			var names = new Dictionary<string, string>();
			Solution renamed = solution;
			if(request.NewName.Length > 0) {
				names[ShortName] = request.NewName;
				string full = Namespace.Length > 0 ? Namespace + "." + request.NewName : request.NewName;
				if(await FindTypeAsync(solution, home, full) is INamedTypeSymbol other) {
					result.Problem = "There is already a class " + full + (other.Locations.FirstOrDefault(l => l.IsInSource) is Location place ? " in " + place.SourceTree.FilePath : " in " + other.ContainingAssembly.Name);
					return result;
				}
				result.ViewModel = await FindViewModelAsync(solution, home) ?? "";
				renamed = await Renamer.RenameSymbolAsync(solution, type, new SymbolRenameOptions(), request.NewName);
			}
			if(request.Members.Count > 0)
				renamed = await RenameMembersAsync(renamed, home, names);

			await FindEditsAsync(solution, renamed, declared);
			await CompareErrorsAsync(known, renamed, names);
			await FindMentionsAsync(solution, names, declared);
			return result;
		}

		#region Event handlers

		/// <summary>Finds the methods in the class and its base classes. The missing ones are added to the part of the class that is written by hand.</summary>
		private async Task FindHandlersAsync(Solution solution, ProjectId home, INamedTypeSymbol type)
		{
			var missing = new List<KeyValuePair<string, string>>();
			foreach(var handler in request.Handlers) {
				IMethodSymbol method = null;
				for(var level = type; level != null && method == null; level = level.BaseType)
					method = level.GetMembers(handler.Key).OfType<IMethodSymbol>().FirstOrDefault(m => ReferenceEquals(level, type) || m.DeclaredAccessibility != Accessibility.Private);
				if(method == null) {
					missing.Add(handler);
					continue;
				}
				var place = method.Locations.FirstOrDefault(l => l.IsInSource);
				result.Handlers.Add(new HandlerPlace { Name = handler.Key, Path = place?.SourceTree.FilePath ?? "", Line = place == null ? 0 : place.GetLineSpan().StartLinePosition.Line + 1 });
			}
			if(missing.Count == 0)
				return;
			// The generated half is written from the markup, so it is not the place for code
			var part = type.DeclaringSyntaxReferences.Where(r => !Path.GetFileName(Path.GetDirectoryName(r.SyntaxTree.FilePath)).Equals("gtk-gui", StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(r => Path.GetFileName(r.SyntaxTree.FilePath).Equals(ShortName + ".cs", StringComparison.OrdinalIgnoreCase))
				.ThenBy(r => r.SyntaxTree.FilePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
			if(part == null) {
				result.Problem = "The class " + request.Type + " has no file written by hand";
				return;
			}
			var declaration = (TypeDeclarationSyntax)await part.GetSyntaxAsync();
			var compilation = await solution.GetProject(home).GetCompilationAsync();
			AddHandlers(part.SyntaxTree.FilePath, declaration, compilation.GetSemanticModel(part.SyntaxTree), missing);
		}

		private void AddHandlers(string path, TypeDeclarationSyntax declaration, SemanticModel model, List<KeyValuePair<string, string>> missing)
		{
			string text = files[path].Text, newLine = text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n", unit = text.Contains("\n\t") ? "\t" : "    ";
			int Line(int at) => text.Take(at).Count(c => c == '\n') + 1;
			int brace = declaration.CloseBraceToken.SpanStart, lineStart = brace == 0 ? 0 : text.LastIndexOf('\n', brace - 1) + 1;
			bool isOwnLine = text.Substring(lineStart, brace - lineStart).Trim().Length == 0;
			string outer = isOwnLine ? text.Substring(lineStart, brace - lineStart) : Regex.Match(text.Substring(lineStart, brace - lineStart), @"^\s*").Value, indent = outer + unit;
			// The new methods look like the class: with the brace on its own line or not
			bool isAllman = Line(declaration.OpenBraceToken.SpanStart) != Line(declaration.Identifier.SpanStart);
			int position = isOwnLine ? lineStart : brace;
			bool isFirst = text.Substring(0, position).TrimEnd().EndsWith("{");
			var block = new System.Text.StringBuilder(isOwnLine ? "" : newLine);
			var lines = new List<int>();
			foreach(var handler in missing) {
				string args = model.Compilation.GetTypeByMetadataName(handler.Value)?.ToMinimalDisplayString(model, brace) ?? handler.Value.Replace('+', '.');
				string sender = model.Compilation.GetSpecialType(SpecialType.System_Object).ToMinimalDisplayString(model, brace);
				if(!isFirst || lines.Count > 0)
					block.Append(newLine);
				lines.Add(Line(position) + block.ToString().Count(c => c == '\n'));
				block.Append(indent).Append("protected void ").Append(handler.Key).Append('(').Append(sender).Append(" sender, ").Append(args).Append(" e)");
				block.Append(isAllman ? newLine + indent + "{" : " {").Append(newLine).Append(indent).Append('}').Append(newLine);
			}
			if(!isOwnLine)
				block.Append(outer);
			var file = new CodeFileEdits { Path = path, Stamp = files[path].Stamp, IsDeclaration = true };
			file.Edits.Add(new CodeEdit { Start = position, Old = "", New = block.ToString() });
			result.Files.Add(file);
			result.Handlers.AddRange(missing.Select((m, i) => new HandlerPlace { Name = m.Key, Path = path, Line = lines[i], IsNew = true }));
		}

		#endregion

		#region Delete and move

		private static bool IsGenerated(string path) => Path.GetFileName(Path.GetDirectoryName(path)).Equals("gtk-gui", StringComparison.OrdinalIgnoreCase);

		/// <summary>The references of the class that are not parts of the class itself. Generated code follows the markup, so it is not counted.</summary>
		private async Task<List<ReferenceLocation>> FindOutsideAsync(Solution solution, INamedTypeSymbol type)
		{
			var own = type.DeclaringSyntaxReferences.Select(r => Tuple.Create(r.SyntaxTree.FilePath, r.Span)).ToList();
			return (await SymbolFinder.FindReferencesAsync(type, solution)).SelectMany(r => r.Locations)
				.Where(l => !own.Any(o => o.Item1.Equals(l.Document.FilePath, StringComparison.OrdinalIgnoreCase) && o.Item2.Contains(l.Location.SourceSpan)))
				.GroupBy(l => l.Document.FilePath + "|" + l.Location.SourceSpan.Start, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
		}

		private async Task FindUsagesAsync(Solution solution, INamedTypeSymbol type, HashSet<string> declared)
		{
			foreach(var reference in type.DeclaringSyntaxReferences.Where(r => !IsGenerated(r.SyntaxTree.FilePath))) {
				var root = await reference.SyntaxTree.GetRootAsync();
				var other = root.DescendantNodes(n => !(n is BaseTypeDeclarationSyntax)).Where(n => n is BaseTypeDeclarationSyntax || n is DelegateDeclarationSyntax)
					.FirstOrDefault(n => !type.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == reference.SyntaxTree && r.Span == n.Span));
				if(other != null) {
					result.Problem = "The file " + reference.SyntaxTree.FilePath + " has other types too, move them to their own files first";
					return;
				}
			}
			foreach(var location in await FindOutsideAsync(solution, type)) {
				string path = location.Document.FilePath;
				if(IsGenerated(path))
					continue;
				var line = location.Location.SourceTree.GetText().Lines.GetLineFromPosition(location.Location.SourceSpan.Start);
				result.Usages.Add(new CodeUsage { Path = path, Line = line.LineNumber + 1, Text = line.ToString().Trim() });
			}
			result.Usages = result.Usages.OrderBy(u => u.Path, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Line).ToList();
			result.Files.AddRange(declared.Select(path => new CodeFileEdits { Path = path, Stamp = files[path].Stamp, IsDeclaration = true }));
			result.ViewModel = await FindViewModelAsync(solution, projects[request.Projects[0].File]) ?? "";
			// The name in texts may be used to find the class while the program runs
			await FindMentionsAsync(solution, new Dictionary<string, string> { [ShortName] = ShortName }, declared);
			result.Mentions.RemoveAll(m => declared.Contains(m.Path) || m.Kind != MentionKind.Text);
		}

		private static bool IsWithin(string space, string outer) => space == outer || space.StartsWith(outer + ".", StringComparison.Ordinal);

		/// <summary>Roslyn has no public way to move a class, so the namespaces and the usings are changed here and the compiler checks the result.</summary>
		private async Task MoveAsync(Solution solution, ProjectId home, INamedTypeSymbol type, HashSet<string> declared)
		{
			string space = Namespace, target = request.NewNamespace, full = target + "." + ShortName;
			if(await FindTypeAsync(solution, home, full) != null) {
				result.Problem = "There is already a class " + full;
				return;
			}
			var known = FindErrorsAsync(solution);
			var edits = new Dictionary<string, List<TextChange>>(StringComparer.OrdinalIgnoreCase);
			var usings = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
			void Change(string path, TextSpan span, string text)
			{
				if(!edits.TryGetValue(path, out var list))
					edits[path] = list = new List<TextChange>();
				if(list.All(c => !c.Span.OverlapsWith(span) && c.Span.Start != span.Start))
					list.Add(new TextChange(span, text));
			}
			void Using(string path, string name)
			{
				if(!usings.TryGetValue(path, out var set))
					usings[path] = set = new HashSet<string>();
				set.Add(name);
			}

			var compilation = await solution.GetProject(home).GetCompilationAsync();
			foreach(var reference in type.DeclaringSyntaxReferences) {
				var declaration = (await reference.GetSyntaxAsync()) as TypeDeclarationSyntax;
				string path = reference.SyntaxTree.FilePath;
				var parent = declaration?.Parent;
				var name = (parent as NamespaceDeclarationSyntax)?.Name ?? (parent as FileScopedNamespaceDeclarationSyntax)?.Name;
				if(name == null || parent.Parent is NamespaceDeclarationSyntax) {
					result.Problem = "The class has to be declared directly in one namespace to be moved: " + path;
					return;
				}
				var members = parent is NamespaceDeclarationSyntax block ? block.Members : ((FileScopedNamespaceDeclarationSyntax)parent).Members;
				if(members.Count > 1) {
					result.Problem = "The namespace in " + path + " has other types too, move them to their own files first";
					return;
				}
				Change(path, name.Span, target);
				// What the class saw without "using" in its old namespace
				var model = compilation.GetSemanticModel(reference.SyntaxTree);
				foreach(var node in declaration.DescendantNodes().OfType<SimpleNameSyntax>()) {
					if(node.Parent is QualifiedNameSyntax qualified && qualified.Right == node || node.Parent is MemberAccessExpressionSyntax access && access.Name == node)
						continue;
					var symbol = model.GetSymbolInfo(node).Symbol;
					var found = symbol as INamedTypeSymbol ?? (symbol as IMethodSymbol)?.ContainingType;
					if(found == null || found.ContainingType != null || symbol is IMethodSymbol method && method.MethodKind != MethodKind.Constructor)
						continue;
					string used = found.ContainingNamespace.IsGlobalNamespace ? "" : found.ContainingNamespace.ToDisplayString();
					if(used.Length > 0 && IsWithin(space, used) && !IsWithin(target, used) && !SymbolEqualityComparer.Default.Equals(found, type))
						Using(path, used);
				}
			}

			foreach(var location in await FindOutsideAsync(solution, type)) {
				string path = location.Document.FilePath;
				var root = await location.Document.GetSyntaxRootAsync();
				var node = root.FindNode(location.Location.SourceSpan, findInsideTrivia: true, getInnermostNodeForTie: true);
				var left = node.Parent is QualifiedNameSyntax qualified && qualified.Right == node ? qualified.Left
					: node.Parent is MemberAccessExpressionSyntax access && access.Name == node ? (SyntaxNode)access.Expression : null;
				if(left != null) {
					Change(path, left.Span, left.ToString().StartsWith("global::") ? "global::" + target : target);
					continue;
				}
				var enclosing = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()).ToList();
				if(!IsWithin(string.Join(".", enclosing), target))
					Using(path, target);
			}

			// Without other types the old namespace disappears, and "using" of it would not compile
			var old = space.Split('.').Aggregate((INamespaceSymbol)compilation.GlobalNamespace, (n, part) => n?.GetNamespaceMembers().FirstOrDefault(m => m.Name == part));
			bool disappears = space.Length > 0 && old != null && old.GetMembers().Count() == 1;
			foreach(var document in solution.Projects.SelectMany(p => p.Documents).GroupBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())) {
				if(!disappears)
					break;
				var root = (CompilationUnitSyntax)await document.GetSyntaxRootAsync();
				foreach(var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias == null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name.ToString() == space)) {
					// The new namespace takes the line of the old one, if the file needs it
					if(usings.TryGetValue(document.FilePath, out var needed) && needed.Remove(target) && root.Usings.All(u => u.Name.ToString() != target))
						Change(document.FilePath, directive.Name.Span, target);
					else
						Change(document.FilePath, root.SyntaxTree.GetText().Lines.GetLineFromPosition(directive.SpanStart).SpanIncludingLineBreak, "");
				}
				if(usings.TryGetValue(document.FilePath, out var added))
					added.Remove(space);
			}

			foreach(var pair in usings.Where(u => u.Value.Count > 0)) {
				var text = files[pair.Key].Text;
				var root = (CompilationUnitSyntax)await CSharpSyntaxTree.ParseText(text).GetRootAsync();
				var present = new HashSet<string>(root.Usings.Where(u => u.Alias == null).Select(u => u.Name.ToString()));
				var missing = pair.Value.Where(n => !present.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
				if(missing.Count == 0)
					continue;
				string newLine = text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";
				int at = root.Usings.Count > 0 ? root.SyntaxTree.GetText().Lines.GetLineFromPosition(root.Usings.Last().Span.End).EndIncludingLineBreak : 0;
				Change(pair.Key, new TextSpan(at, 0), string.Concat(missing.Select(n => "using " + n + ";" + newLine)));
			}

			var moved = solution;
			foreach(var pair in edits) {
				var source = SourceText.From(files[pair.Key].Text).WithChanges(pair.Value.OrderBy(c => c.Span.Start));
				foreach(var document in solution.Projects.SelectMany(p => p.Documents).Where(d => d.FilePath.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)))
					moved = moved.WithDocumentText(document.Id, source);
				var file = new CodeFileEdits { Path = pair.Key, Stamp = files[pair.Key].Stamp, IsDeclaration = declared.Contains(pair.Key) };
				file.Edits.AddRange(pair.Value.OrderBy(c => c.Span.Start).Select(c => new CodeEdit { Start = c.Span.Start, Old = files[pair.Key].Text.Substring(c.Span.Start, c.Span.Length), New = c.NewText }));
				result.Files.Add(file);
			}
			await CompareErrorsAsync(known, moved, new Dictionary<string, string>());

			// The full name may stay in texts and comments
			var pattern = new Regex(@"(?<![\w.])" + Regex.Escape(request.Type) + @"(?!\w)");
			foreach(var pair in files.Where(f => !declared.Contains(f.Key)).OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)) {
				var matches = pattern.Matches(pair.Value.Text);
				if(matches.Count == 0)
					continue;
				var root = await CSharpSyntaxTree.ParseText(pair.Value.Text).GetRootAsync();
				foreach(Match match in matches)
					if(Classify(root, match.Index, out _) is MentionKind kind && kind != MentionKind.Unknown)
						result.Mentions.Add(new CodeMention { Path = pair.Key, Stamp = pair.Value.Stamp, Start = match.Index, Old = match.Value, New = full, Kind = kind });
			}
		}

		#endregion

		#region Loading

		private Solution Load()
		{
			foreach(var project in request.Projects)
				projects[project.File] = ProjectId.CreateNewId();
			var own = new HashSet<string>(request.Projects.Select(p => p.AssemblyName), StringComparer.OrdinalIgnoreCase);
			var libraries = FindLibraries(own);
			Parallel.ForEach(request.Projects.SelectMany(p => p.Files).Distinct(StringComparer.OrdinalIgnoreCase), file => files[file] = SourceFile.Read(file));
			var infos = request.Projects.Select(project => {
				var id = projects[project.File];
				var documents = project.Files.Select(f => DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(f), filePath: f,
					loader: TextLoader.From(TextAndVersion.Create(SourceText.From(files[f].Text), VersionStamp.Default, f))));
				return ProjectInfo.Create(id, VersionStamp.Default, project.AssemblyName, project.AssemblyName, LanguageNames.CSharp, project.File, documents: documents, metadataReferences: libraries,
					projectReferences: project.References.Where(projects.ContainsKey).Where(r => projects[r] != id).Select(r => new ProjectReference(projects[r])).Distinct(),
					compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default),
					parseOptions: new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: project.Symbols));
			}).ToList();
			return new AdhocWorkspace().AddSolution(SolutionInfo.Create(SolutionId.CreateNewId(), VersionStamp.Default, projects: infos));
		}

		/// <summary>
		/// The built libraries without the projects whose code is read. If there are several versions of one, the newest is taken, like in a build.
		/// </summary>
		private List<MetadataReference> FindLibraries(HashSet<string> own)
		{
			var candidates = request.Libraries.SelectMany(l => Directory.Exists(l) ? Directory.GetFiles(l, "*.dll").Concat(Directory.GetFiles(l, "*.exe")) : File.Exists(l) ? new[] { l } : new string[0])
				.Concat(FrameworkFiles()).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !own.Contains(Path.GetFileNameWithoutExtension(f))).ToList();
			return candidates.AsParallel().AsOrdered().Select(f => {
				try {
					return Tuple.Create(f, AssemblyName.GetAssemblyName(f));
				} catch(Exception ex) when(ex is BadImageFormatException || ex is IOException) {
					// Not a library of .NET
					return null;
				}
			}).Where(f => f != null && !own.Contains(f.Item2.Name)).AsSequential()
				.GroupBy(f => f.Item2.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(f => f.Item2.Version).First())
				.Select(f => (MetadataReference)MetadataReference.CreateFromFile(f.Item1)).ToList();
		}

		private IEnumerable<string> FrameworkFiles()
		{
			string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Reference Assemblies\Microsoft\Framework\.NETFramework");
			var folders = Directory.Exists(root) ? Directory.GetDirectories(root, "v4.*").Where(d => File.Exists(Path.Combine(d, "mscorlib.dll"))).OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Substring(1), out var v) ? v : new Version(0, 0)).ToList() : new List<string>();
			string folder = folders.FirstOrDefault(d => Path.GetFileName(d) == "v" + request.Projects[0].Framework) ?? folders.FirstOrDefault()
				?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework\v4.0.30319");
			return Directory.GetFiles(folder, "*.dll").Concat(Directory.Exists(Path.Combine(folder, "Facades")) ? Directory.GetFiles(Path.Combine(folder, "Facades"), "*.dll") : new string[0]);
		}

		#endregion

		private static async Task<INamedTypeSymbol> FindTypeAsync(Solution solution, ProjectId project, string name) => (await solution.GetProject(project).GetCompilationAsync()).Assembly.GetTypeByMetadataName(name);

		/// <summary>Some MVVM libraries find Views.OrderView for ViewModels.OrderViewModel by the names alone.</summary>
		private async Task<string> FindViewModelAsync(Solution solution, ProjectId home)
		{
			var match = Regex.Match(request.Type, @"^(.+)\.Views((?:\.\w+)*)\.(\w+)View$");
			if(!match.Success)
				return null;
			string name = match.Result("$1.ViewModels$2.$3ViewModel");
			return (await solution.GetProject(home).GetCompilationAsync()).GetTypesByMetadataName(name).Any() ? name : null;
		}

		private async Task<Solution> RenameMembersAsync(Solution solution, ProjectId home, Dictionary<string, string> names)
		{
			string typeName = request.NewName.Length == 0 ? request.Type : (Namespace.Length > 0 ? Namespace + "." : "") + request.NewName;
			var type = await FindTypeAsync(solution, home, typeName);
			bool Has(INamedTypeSymbol owner, string name) => owner.GetMembers(name).Any(m => m is IFieldSymbol || m is IMethodSymbol || m is IPropertySymbol);
			var found = request.Members.Where(m => Has(type, m.Key)).ToList();
			result.Missing.AddRange(request.Members.Select(m => m.Key).Except(found.Select(m => m.Key)));
			var old = new HashSet<string>(found.Select(m => m.Key));
			var steps = new List<KeyValuePair<string, string>>();
			var last = new List<KeyValuePair<string, string>>();
			foreach(var member in found) {
				names[member.Key] = member.Value;
				if(Has(type, member.Value) && !old.Contains(member.Value)) {
					result.Problem = "The class " + typeName + " already has " + member.Value + " in its code";
					return solution;
				}
				// Two members may exchange their names
				string free = old.Contains(member.Value) ? member.Value + "_" + Guid.NewGuid().ToString("N") : member.Value;
				steps.Add(new KeyValuePair<string, string>(member.Key, free));
				if(free != member.Value)
					last.Add(new KeyValuePair<string, string>(free, member.Value));
			}
			foreach(var step in steps.Concat(last)) {
				type = await FindTypeAsync(solution, home, typeName);
				var member = type.GetMembers(step.Key).First(m => m is IFieldSymbol || m is IMethodSymbol || m is IPropertySymbol);
				solution = await Renamer.RenameSymbolAsync(solution, member, new SymbolRenameOptions(RenameOverloads: true), step.Value);
			}
			return solution;
		}

		private async Task FindEditsAsync(Solution before, Solution after, HashSet<string> declared)
		{
			foreach(var id in after.GetChanges(before).GetProjectChanges().SelectMany(p => p.GetChangedDocuments())) {
				var old = before.GetDocument(id);
				// A file may belong to several projects
				if(result.Files.Any(f => f.Path.Equals(old.FilePath, StringComparison.OrdinalIgnoreCase)))
					continue;
				string text = files[old.FilePath].Text;
				var changes = await after.GetDocument(id).GetTextChangesAsync(old);
				var file = new CodeFileEdits { Path = old.FilePath, Stamp = files[old.FilePath].Stamp, IsDeclaration = declared.Contains(old.FilePath) };
				file.Edits.AddRange(changes.OrderBy(c => c.Span.Start).Select(c => WholeWord(text, c)));
				if(file.Edits.Count > 0)
					result.Files.Add(file);
			}
			foreach(var path in declared.Where(d => result.Files.All(f => !f.Path.Equals(d, StringComparison.OrdinalIgnoreCase))))
				result.Files.Add(new CodeFileEdits { Path = path, Stamp = files[path].Stamp, IsDeclaration = true });
		}

		/// <summary>The comparison of texts may leave the common part of both names out.</summary>
		private static CodeEdit WholeWord(string text, TextChange change)
		{
			bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
			int start = change.Span.Start, end = change.Span.End;
			while(start > 0 && IsWord(text[start - 1]))
				start--;
			while(end < text.Length && IsWord(text[end]))
				end++;
			return new CodeEdit { Start = start, Old = text.Substring(start, end - start), New = text.Substring(start, change.Span.Start - start) + change.NewText + text.Substring(change.Span.End, end - change.Span.End) };
		}

		private static async Task<List<Diagnostic>> FindErrorsAsync(Solution solution) =>
			(await Task.WhenAll(solution.ProjectIds.Select(id => Task.Run(async () => (await solution.GetProject(id).GetCompilationAsync()).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList())))).SelectMany(d => d).ToList();

		/// <summary>The libraries on disk may be old, so there may be errors before the rename. Only the new ones matter.</summary>
		private async Task CompareErrorsAsync(Task<List<Diagnostic>> before, Solution after, Dictionary<string, string> names)
		{
			var back = names.GroupBy(n => n.Value).ToDictionary(g => g.Key, g => g.First().Key);
			string Key(Diagnostic error) => error.Id + "|" + error.Location.SourceTree?.FilePath + "|" + error.Location.GetLineSpan().StartLinePosition.Line + "|"
				+ Regex.Replace(error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), @"\w+", m => back.TryGetValue(m.Value, out var old) ? old : m.Value);
			var known = new HashSet<string>((await before).Select(Key));
			result.NewErrors.AddRange((await FindErrorsAsync(after)).Where(e => !known.Contains(Key(e)))
				.Select(e => Path.GetFileName(e.Location.SourceTree?.FilePath) + ":" + (e.Location.GetLineSpan().StartLinePosition.Line + 1) + " " + e.Id + " " + e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Distinct().Take(50));
		}

		private async Task FindMentionsAsync(Solution solution, Dictionary<string, string> names, HashSet<string> declared)
		{
			if(names.Count == 0)
				return;
			var pattern = new Regex(@"(?<!\w)(?:" + string.Join("|", names.Keys.Select(Regex.Escape)) + @")(?!\w)");
			var edited = result.Files.ToDictionary(f => f.Path, f => new HashSet<int>(f.Edits.SelectMany(e => Enumerable.Range(e.Start, e.Old.Length))), StringComparer.OrdinalIgnoreCase);
			// Members are private to the class, and the same names elsewhere mean other things
			bool isClass = request.NewName.Length > 0;
			var found = new ConcurrentBag<CodeMention>();
			void Add(string path, SourceFile file, Match match, MentionKind kind) =>
				found.Add(new CodeMention { Path = path, Stamp = file.Stamp, Start = match.Index, Old = match.Value, New = names[match.Value], Kind = kind });

			var documents = solution.Projects.SelectMany(p => p.Documents).Where(d => isClass || declared.Contains(d.FilePath)).GroupBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
			await Task.WhenAll(documents.Select(document => Task.Run(async () => {
				var file = files[document.FilePath];
				var matches = pattern.Matches(file.Text).Cast<Match>().Where(m => !edited.TryGetValue(document.FilePath, out var spans) || !spans.Contains(m.Index)).ToList();
				if(matches.Count == 0)
					return;
				var root = await document.GetSyntaxRootAsync();
				SemanticModel model = null;
				foreach(var match in matches) {
					var kind = Classify(root, match.Index, out var token);
					if(kind == MentionKind.Unknown) {
						// The same name of something else is known to the compiler
						model = model ?? await document.GetSemanticModelAsync();
						if(IsKnown(model, token))
							continue;
					}
					Add(document.FilePath, file, match, kind);
				}
			})));
			var read = new HashSet<string>(files.Keys, StringComparer.OrdinalIgnoreCase);
			if(isClass)
				Parallel.ForEach(request.OtherFiles.Where(f => !read.Contains(f)), path => {
					SourceFile file;
					try {
						file = SourceFile.Read(path);
					} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
						return;
					}
					var matches = pattern.Matches(file.Text);
					if(matches.Count == 0)
						return;
					var root = CSharpSyntaxTree.ParseText(file.Text, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
					foreach(Match match in matches)
						// These projects do not refer to the project of the class
						if(Classify(root, match.Index, out _) is MentionKind kind && kind != MentionKind.Unknown)
							Add(path, file, match, kind);
				});
			result.Mentions.AddRange(found.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Start));
		}

		private static MentionKind Classify(SyntaxNode root, int position, out SyntaxToken token)
		{
			token = root.FindToken(position);
			if(token.Span.Contains(position))
				return token.IsKind(SyntaxKind.IdentifierToken) ? MentionKind.Unknown : MentionKind.Text;
			return root.FindTrivia(position).IsKind(SyntaxKind.DisabledTextTrivia) ? MentionKind.InactiveCode : MentionKind.Comment;
		}

		private static bool IsKnown(SemanticModel model, SyntaxToken token)
		{
			var node = token.Parent;
			if(model.GetDeclaredSymbol(node) != null)
				return true;
			var info = model.GetSymbolInfo(node);
			return info.Symbol != null && info.Symbol.Kind != SymbolKind.ErrorType || info.CandidateSymbols.Length > 0 || model.GetAliasInfo(node) != null || node is NameEqualsSyntax || node.Parent is NameColonSyntax || model.GetTypeInfo(node).Type is ITypeSymbol type && type.TypeKind != TypeKind.Error;
		}
	}
}

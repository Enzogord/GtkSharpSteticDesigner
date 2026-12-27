using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Where an event handler is in the code.</summary>
	public sealed class HandlerPlace
	{
		public string Name, Path = "";
		public int Line;
		/// <summary>The method does not exist yet and is a part of the changes.</summary>
		public bool IsNew;
	}

	/// <summary>The methods of the class that the signals of a view refer to.</summary>
	public static class EventHandlers
	{
		/// <summary>Names of the handlers of a view and the classes of their arguments.</summary>
		public static IReadOnlyList<KeyValuePair<string, string>> Of(XmlElement view, TypeCatalog catalog) =>
			view.SelectNodes("descendant::signal").OfType<XmlElement>()
				.Select(s => {
					var owner = (XmlElement)s.ParentNode;
					string name = s.GetAttribute("name");
					string args = owner.LocalName == "widget" ? catalog.FindEventArgs(owner.GetAttribute("class"), name) : name == "Changed" ? "Gtk.ChangedArgs" : "System.EventArgs";
					return new KeyValuePair<string, string>(s.GetAttribute("handler"), args);
				})
				.Where(h => h.Key.Length > 0).GroupBy(h => h.Key).Select(g => g.First()).ToList();

		/// <summary>
		/// Finds the methods with the compiler. The changes add the missing ones and are not written yet. Throws EditException if the code cannot be read.
		/// </summary>
		public static async Task<Tuple<ChangeSet, IReadOnlyList<HandlerPlace>>> FindAsync(CodeRenamer renamer, SteticSolution solution, string steticFile, string id,
			IEnumerable<KeyValuePair<string, string>> handlers, CancellationToken cancel = default)
		{
			var changes = new ChangeSet();
			var request = await Task.Run(() => CodeScope.For(solution, steticFile, id, null));
			request.Handlers.AddRange(handlers);
			var found = await renamer.FindAsync(request, cancel);
			if(found.Problem.Length > 0)
				throw new EditException(found.Problem);
			await Task.Run(() => changes.Add(found, path => false));
			return Tuple.Create(changes, (IReadOnlyList<HandlerPlace>)found.Handlers);
		}

		/// <summary>
		/// The hand written file of the class of a view and the line of its declaration, null if the project has none. A file named after the class is preferred.
		/// </summary>
		public static HandlerPlace FindClass(string steticFile, string id)
		{
			string project = ProjectResources.FindProjectFile(steticFile);
			if(project == null)
				return null;
			string own = id.Substring(id.LastIndexOf('.') + 1), space = id.Substring(0, Math.Max(0, id.LastIndexOf('.')));
			var declaration = new Regex(@"^[^\r\n/]*\bclass\s+" + Regex.Escape(own) + @"\b", RegexOptions.Multiline);
			var inSpace = new Regex(@"\bnamespace\s+" + Regex.Escape(space) + @"\b(?!\.)");
			var files = new CodeProject(project).Files.Where(f => !Path.GetFileName(Path.GetDirectoryName(f)).Equals("gtk-gui", StringComparison.OrdinalIgnoreCase)).ToList();
			// Most classes are in files of their names, the rest of the project is read only for the others
			foreach(var group in files.GroupBy(f => Path.GetFileNameWithoutExtension(f).Equals(own, StringComparison.OrdinalIgnoreCase)).OrderByDescending(g => g.Key)) {
				foreach(var file in group.OrderBy(f => f.Length)) {
					string text = SourceFile.Read(file).Text;
					var match = declaration.Match(text);
					if(match.Success && (space.Length == 0 || inSpace.IsMatch(text)))
						return new HandlerPlace { Name = own, Path = file, Line = text.Take(match.Index).Count(c => c == '\n') + 1 };
				}
			}
			return null;
		}

		/// <summary>
		/// The names that have no method in the files of the class and of its base classes, as far as the text tells. It is quick and does not start the compiler.
		/// </summary>
		public static IReadOnlyList<string> FindWithoutMethod(string steticFile, string id, IEnumerable<string> names)
		{
			var rest = names.Distinct().ToList();
			string project = ProjectResources.FindProjectFile(steticFile);
			if(project == null || rest.Count == 0)
				return new string[0];
			var files = new CodeProject(project).Files.AsParallel().Where(f => !Path.GetFileName(Path.GetDirectoryName(f)).Equals("gtk-gui", StringComparison.OrdinalIgnoreCase))
				.Select(f => SourceFile.Read(f).Text).ToList();
			string own = id.Substring(id.LastIndexOf('.') + 1), space = id.Substring(0, Math.Max(0, id.LastIndexOf('.')));
			var classes = new Queue<string>(new[] { own });
			var seen = new HashSet<string>();
			bool isFound = false;
			while(classes.Count > 0 && rest.Count > 0) {
				string name = classes.Dequeue();
				if(!seen.Add(name))
					continue;
				var declaration = new Regex(@"\bclass\s+" + Regex.Escape(name) + @"\b(?:\s*<[^>{]*>)?(?:\s*:\s*([\w.]+))?");
				foreach(var text in files) {
					var matches = declaration.Matches(text);
					// Views of different namespaces often have the same names and handlers
					if(matches.Count == 0 || name == own && space.Length > 0 && !text.Contains("namespace " + space))
						continue;
					isFound = true;
					rest.RemoveAll(h => Regex.IsMatch(text, @"[\w>\]]\s+" + Regex.Escape(h) + @"\s*(?:<[^>()]*>)?\("));
					foreach(Match match in matches)
						if(match.Groups[1].Success)
							classes.Enqueue(match.Groups[1].Value.Substring(match.Groups[1].Value.LastIndexOf('.') + 1));
				}
			}
			return isFound ? rest : new List<string>();
		}
	}
}

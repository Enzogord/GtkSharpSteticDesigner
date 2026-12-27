using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>A view that an agent wants to edit although saving would replace something in its code file.</summary>
	public sealed class AgentQuestion
	{
		internal OpenedProject Project;
		internal string Code;
		public CodeUpdate Update { get; internal set; }
		public string Id => Update.Id;
	}

	/// <summary>
	/// What an agent connected to the window does. It works with any view and does not switch the one the user looks at.
	/// Its edits stay unsaved like the edits of the user.
	/// </summary>
	public sealed partial class DesignerModel
	{
		private readonly HashSet<Tuple<OpenedProject, string>> agentViews = new HashSet<Tuple<OpenedProject, string>>();
		private readonly List<AgentQuestion> agentQuestions = new List<AgentQuestion>();
		private readonly Dictionary<object, string> agents = new Dictionary<object, string>();
		private bool agentMaySave;
		private int saving;
		/// <summary>Saving and creating a view both write gui.stetic as a whole, so they wait for each other.</summary>
		private readonly SemaphoreSlim writing = new SemaphoreSlim(1, 1);
		private Task creation = Task.CompletedTask;

		/// <summary>The connected agents, empty if there are none.</summary>
		public string AgentStatus => agents.Count == 0 ? "" : "Agent connected: " + string.Join(", ", agents.Values.Distinct());
		/// <summary>Unsaved views that an agent has changed.</summary>
		public IReadOnlyList<ViewItem> AgentViews => agentViews.Select(v => v.Item1.Items.FirstOrDefault(i => i.Id == v.Item2)).Where(i => i != null).OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToList();
		public AgentQuestion AgentQuestion => agentQuestions.FirstOrDefault();

		/// <summary>Agents may write to disk: save their edits and create views. The window remembers it.</summary>
		public bool AgentMaySave
		{
			get => agentMaySave;
			set {
				agentMaySave = value;
				Changed();
			}
		}

		/// <summary>The name is null when the agent has gone.</summary>
		internal void SetAgent(object connection, string name)
		{
			if(agents.TryGetValue(connection, out var known) ? known == name : name == null)
				return;
			if(name == null)
				agents.Remove(connection);
			else
				agents[connection] = name;
			Changed(nameof(AgentStatus));
		}

		private void UpdateAgentViews()
		{
			agentViews.RemoveWhere(v => !projects.Contains(v.Item1) || !v.Item1.Modified.Contains(v.Item2));
			agentQuestions.RemoveAll(q => !projects.Contains(q.Project) || q.Project.Document.FindView(q.Id) == null);
			Changed(nameof(AgentViews));
			Changed(nameof(AgentQuestion));
		}

		/// <summary>The answer of the user to the first question.</summary>
		public void AnswerAgent(bool agrees)
		{
			var question = AgentQuestion;
			if(question == null)
				return;
			if(agrees)
				question.Project.Agreed[question.Id] = question.Code;
			agentQuestions.Remove(question);
			Changed(nameof(AgentQuestion));
		}

		internal IReadOnlyList<OpenedProject> Projects => projects;

		/// <summary>The full name of a view, or its last part if only one view has it.</summary>
		internal Tuple<OpenedProject, SteticView> FindForAgent(string name)
		{
			if(projects.Count == 0)
				throw new EditException("Nothing is open in the designer. Ask the user to open a solution or a project");
			if(FindProject(name) is OpenedProject exact)
				return Tuple.Create(exact, exact.Document.FindView(name));
			var found = projects.SelectMany(p => p.Document.Views.Where(v => v.Id.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)).Select(v => Tuple.Create(p, v))).ToList();
			if(found.Count == 1)
				return found[0];
			throw new EditException(found.Count == 0 ? "There is no view " + name + ". Use list_views to find it" : "There are several views " + name + ": " + string.Join(", ", found.Select(f => f.Item2.Id)));
		}

		internal async Task<Tools> ToolsForAgentAsync(OpenedProject opened)
		{
			try {
				return await ToolsAsync(opened);
			} catch(Exception ex) when(IsFileProblem(ex)) {
				throw new EditException("The libraries could not be read: " + ex.Message);
			}
		}

		internal async Task<IReadOnlyDictionary<string, string>> DefaultsForAgentAsync(OpenedProject opened, string type)
		{
			await LoadDefaultsAsync(opened, type);
			return opened.Defaults.TryGetValue(type, out var known) ? known : null;
		}

		internal async Task<RenderResult> DrawForAgentAsync(string name, string reveal, bool hidden, bool empty)
		{
			var opened = FindForAgent(name).Item1;
			var tools = await ToolsForAgentAsync(opened);
			var view = FindForAgent(name).Item2;
			return await renderer.RenderAsync(new RenderRequest {
				Libraries = tools.Libraries ?? new string[0], ChangedViews = ChangedViews(opened), SteticFile = opened.SteticFile, View = view.Id, Markup = view.Element.OuterXml, Reveal = reveal, ShowHidden = hidden, ShowEmpty = empty
			});
		}

		/// <summary>Makes all edits of the call or none. Edits with the same task are one step of undo. Throws an exception with the reason if they are not possible.</summary>
		internal async Task<T> EditForAgentAsync<T>(string name, string task, Func<ViewEditor, Tools, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>, T> edit)
		{
			var opened = FindForAgent(name).Item1;
			var tools = await ToolsForAgentAsync(opened);
			// The code of the views that are being saved is already generated
			while(saving > 0)
				await Task.Delay(20);
			if(tools != opened.Ready)
				throw new EditException("The libraries have just been replaced, repeat the call");
			// The file may have been read again meanwhile
			var view = FindForAgent(name).Item2;
			if(!opened.Editors.TryGetValue(view.Id, out var editor))
				opened.Editors[view.Id] = editor = new ViewEditor(opened.Document, view, tools.Catalog, tools.Conventions);
			string before = view.Element.OuterXml, code = null;
			CodeUpdate replaced;
			try {
				replaced = ConfirmReplacing == null ? null : FindReplaced(opened, view, tools, out code);
			} catch(Exception ex) when(IsFileProblem(ex)) {
				throw new EditException("The code file could not be read: " + ex.Message);
			}
			editor.IsHeld = replaced != null;
			T result;
			try {
				result = editor.Together(task, () => edit(editor, tools, opened.Defaults));
			} catch(EditHeldException) {
				agentQuestions.RemoveAll(q => q.Project == opened && q.Id == view.Id);
				agentQuestions.Add(new AgentQuestion { Project = opened, Update = replaced, Code = code });
				Changed(nameof(AgentQuestion));
				throw new EditException("Nothing is changed yet. The code file of " + view.Id + " already differs from the markup, and saving will write it again from the markup. The user has to agree first: ask them to press \"Review...\" in the designer window, and then repeat the call. Differences:\n"
					+ string.Join("\n", replaced.Differences.Take(30)));
			} finally {
				editor.IsHeld = false;
				// Taking an edit back replaces the elements of the markup, and the tree still has the edited ones
				if(view.Element.OuterXml == before && opened == project && view.Id == CurrentView && Root.Markup != view.Element)
					ShowUnchanged();
			}
			if(view.Element.OuterXml != before) {
				agentViews.Add(Tuple.Create(opened, view.Id));
				await ShowEditOfAgentAsync(opened, view.Id);
			}
			return result;
		}

		private async Task ShowEditOfAgentAsync(OpenedProject opened, string view)
		{
			if(opened == project && view == CurrentView) {
				RebuildTree(Selected.Id);
				Notify();
				await RefreshAsync();
				return;
			}
			NotifyState();
			// The open view may show the changed one as its control
			if(Root?.All().Any(n => n.Type == view) == true)
				await DrawAsync(++version);
		}

		/// <summary>Takes back the last task of the agent, if the user has not edited the view after it.</summary>
		internal async Task UndoForAgentAsync(string name)
		{
			while(saving > 0)
				await Task.Delay(20);
			var found = FindForAgent(name);
			if(!found.Item1.Editors.TryGetValue(found.Item2.Id, out var editor) || !editor.IsLast(null))
				throw new EditException("The last edit of " + found.Item2.Id + " was not made by an agent, or there are no edits. Only the user can undo it");
			editor.IsHeld = false;
			editor.Undo();
			await ShowEditOfAgentAsync(found.Item1, found.Item2.Id);
		}

		internal const string PermissionText = "Let agents save changes and create views";

		/// <summary>Creates a view on disk at once. The user goes on looking at the same view.</summary>
		internal async Task CreateForAgentAsync(OpenedProject opened, NewView view)
		{
			if(!AgentMaySave)
				throw new EditException("Creating views is not allowed, because it writes to disk at once. Ask the user to select \"" + PermissionText + "\" in Tools > Connect agent...");
			await ToolsForAgentAsync(opened);
			if(view.FindProblem(opened.Document) is string problem)
				throw new EditException(problem);
			if(!await CreateAsync(opened, view))
				throw new EditException("The files of " + view.Id + " are created, but the project could not be read again: " + (opened.Conflicts.Count > 0 ? "changed both here and on disk: " + string.Join(", ", opened.Conflicts) : Error) + ". Ask the user to look at the designer");
			await RefreshMarksAsync();
		}

		/// <summary>Saves the edits of the agent. Throws an exception with the reason if they are not saved.</summary>
		internal async Task<IReadOnlyList<string>> SaveForAgentAsync()
		{
			if(!AgentMaySave)
				throw new EditException("Saving is not allowed. The edits stay unsaved in the designer: the user can save them there or select \"" + PermissionText + "\" in Tools > Connect agent...");
			void CheckOwn()
			{
				var own = projects.SelectMany(p => p.Modified.Select(id => Tuple.Create(p, id))).Where(v => !agentViews.Contains(v)).ToList();
				if(own.Count > 0)
					throw new EditException("Not saved: there are also unsaved changes of the user in " + string.Join(", ", own.Select(v => v.Item2)) + ". Ask the user to save");
			}
			CheckOwn();
			if(!IsModified)
				throw new EditException("There is nothing to save");
			var saved = ModifiedViews.ToList();
			var losses = await FindLossesOnSaveAsync();
			if(losses.Count > 0)
				throw new EditException("Not saved: saving would remove code that is not in the markup. Ask the user to save. It would remove:\n" + string.Join("\n", losses.SelectMany(l => l.Losses.Select(t => l.Id + ": " + t))));
			var renames = await FindRenamedMembersAsync();
			await FindChangesAsync(renames);
			foreach(var rename in renames) {
				string problem = rename.Problem.Length > 0 ? rename.Problem : rename.Changes.NewErrors.FirstOrDefault();
				if(problem != null)
					throw new EditException("Not saved: the new names in " + rename.Id + " cannot be written into its code: " + problem);
			}
			CheckOwn();
			if(!AgentMaySave || !await SaveAsync(renames))
				throw new EditException(Conflicts.Count > 0 ? "Not saved: changed both here and on disk: " + string.Join(", ", Conflicts) + ". The user has to choose the version" : Error.Length > 0 ? Error : "Not saved");
			if(Notice.Length > 0)
				saved.Add(Notice);
			foreach(var changes in renames.Select(r => r.Changes)) {
				saved.AddRange(changes.Files.Where(f => f.IsChanged).Select(f => "new names in " + f.Path));
				saved.AddRange(changes.Options.Select(o => "the old name is still in a text or comment in " + o.File.Path + ", line " + o.Line));
			}
			return saved;
		}
	}
}

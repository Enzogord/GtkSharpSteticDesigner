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
	/// What an agent connected to the window does. It works with any view and does not switch the one the user looks at: changed views get tabs in the background.
	/// Its edits stay unsaved like the edits of the user.
	/// </summary>
	public sealed partial class DesignerModel
	{
		private readonly HashSet<Tuple<OpenedProject, string>> agentViews = new HashSet<Tuple<OpenedProject, string>>();
		/// <summary>The views as they were left by undo_task, for redo_task.</summary>
		private readonly Dictionary<Tuple<OpenedProject, string>, Stack<string>> agentUndone = new Dictionary<Tuple<OpenedProject, string>, Stack<string>>();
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

		/// <summary>With a preview set the view is filled with made up data.</summary>
		internal async Task<RenderResult> DrawForAgentAsync(string name, string reveal, bool hidden, bool empty, string preview = "")
		{
			var opened = FindForAgent(name).Item1;
			var tools = await ToolsForAgentAsync(opened);
			var view = FindForAgent(name).Item2;
			return await renderer.RenderAsync(new RenderRequest {
				Libraries = tools.Libraries ?? new string[0], ChangedViews = ChangedViews(opened), SteticFile = opened.SteticFile, View = view.Id, Markup = view.Element.OuterXml, Reveal = reveal, ShowHidden = hidden, ShowEmpty = empty, Preview = preview, PreviewPicture = preview.Length > 0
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
			bool isShown = CurrentView != null;
			await OpenForAgentAsync(opened, view);
			if(!isShown)
				return;
			NotifyState();
			// The open view may show the changed one as its control, also inside another control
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
			var key = Tuple.Create(found.Item1, found.Item2.Id);
			if(!agentUndone.TryGetValue(key, out var undone))
				agentUndone[key] = undone = new Stack<string>();
			undone.Push(found.Item1.Document.FindView(found.Item2.Id).Element.OuterXml);
			await ShowEditOfAgentAsync(found.Item1, found.Item2.Id);
		}

		/// <summary>Makes again the task the agent has taken back, if the view has not been edited since then.</summary>
		internal async Task RedoForAgentAsync(string name)
		{
			while(saving > 0)
				await Task.Delay(20);
			var found = FindForAgent(name);
			if(!found.Item1.Editors.TryGetValue(found.Item2.Id, out var editor) || !editor.CanRedo
				|| !agentUndone.TryGetValue(Tuple.Create(found.Item1, found.Item2.Id), out var undone) || undone.Count == 0 || undone.Peek() != found.Item2.Element.OuterXml)
				throw new EditException("There is no undone task of yours in " + found.Item2.Id + ", or the view has been edited after the undo");
			editor.IsHeld = false;
			editor.Redo();
			undone.Pop();
			agentViews.Add(Tuple.Create(found.Item1, found.Item2.Id));
			await ShowEditOfAgentAsync(found.Item1, found.Item2.Id);
		}

		private void CheckMayWrite(string what)
		{
			if(!AgentMaySave)
				throw new EditException(what + " is not allowed, because it writes to disk at once. Ask the user to select \"" + PermissionText + "\" in Tools > Connect agent...");
		}

		/// <summary>The marks are a few seconds old otherwise.</summary>
		internal async Task FreshMarksAsync()
		{
			// Without the snapshot of the code after opening there is nothing to compare with
			await background;
			while(marking)
				await Task.Delay(20);
			await RefreshMarksAsync();
		}

		/// <summary>The row of a view in the list.</summary>
		private ViewItem ItemForAgent(string name)
		{
			var found = FindForAgent(name);
			return found.Item1.Items.First(i => i.Id == found.Item2.Id);
		}

		/// <summary>Writes the code of views whose code files do not match the markup. Code that would lose something is left to the user.</summary>
		internal async Task<IReadOnlyList<string>> UpdateCodeForAgentAsync(IEnumerable<string> names)
		{
			CheckMayWrite("Updating the code");
			var items = names.Select(ItemForAgent).Distinct().ToList();
			await FreshMarksAsync();
			var updates = await PrepareUpdatesAsync(items);
			if(updates.Count > 0 && !await UpdateCodeAsync(updates.Where(u => u.Losses.Count == 0).ToList()))
				throw new EditException(Error);
			return items.Select(item => {
				var update = updates.FirstOrDefault(u => u.Id == item.Id && u.Project == item.Project);
				if(item.IsModified)
					return item.Id + ": not written, the view has unsaved changes, saving writes its code";
				if(update == null)
					return item.Id + (item.IsMismatched ? ": not written, " + item.Mismatch : ": the code already matches the markup");
				return update.Losses.Count == 0 ? item.Id + ": written"
					: item.Id + ": not written, it would remove code that is not in the markup, the user has to do it: " + string.Join("; ", update.Losses);
			}).ToList();
		}

		internal async Task<string> RenameForAgentAsync(string name, string newName, string space)
		{
			CheckMayWrite("Renaming a view");
			while(saving > 0)
				await Task.Delay(20);
			var item = ItemForAgent(name);
			var rename = NewRename(item, newName.Length > 0 ? newName : item.Name, space);
			if(rename.FindProblem(item.Project.Document) is string problem)
				throw new EditException(problem);
			void CheckSaved()
			{
				var unsaved = UnsavedForRename(item);
				if(unsaved.Count > 0)
					throw new EditException("Save the changes first: " + string.Join(", ", unsaved));
			}
			CheckSaved();
			var changes = await FindRenameAsync(rename);
			if(changes.NewErrors.Count > 0)
				throw new EditException("Not renamed, the code would not compile:\n" + string.Join("\n", changes.NewErrors.Take(10)));
			CheckMayWrite("Renaming a view");
			bool isShown = project == item.Project && CurrentView == item.Id;
			await RenameViewAsync(item, rename, changes);
			if(isShown)
				await ShowAsync(rename.NewId);
			var lines = new List<string> { item.Id + " is now " + rename.NewId + ". Written to disk:" };
			lines.AddRange(changes.Files.Where(f => f.IsChanged).Select(f => f.NewPath));
			lines.AddRange(changes.Options.Select(o => "The old name is still in a text or comment in " + o.File.Path + ", line " + o.Line));
			lines.AddRange(changes.Warnings);
			return string.Join("\n", lines);
		}

		internal async Task<string> DeleteForAgentAsync(string name)
		{
			CheckMayWrite("Deleting a view");
			while(saving > 0)
				await Task.Delay(20);
			var item = ItemForAgent(name);
			var unsaved = UnsavedForRename(item);
			if(unsaved.Count > 0)
				throw new EditException("Save the changes first: " + string.Join(", ", unsaved));
			var deletion = await FindDeletionAsync(item);
			if(deletion.Usages.Count > 0)
				throw new EditException(item.Id + " is used, so it cannot be deleted:\n" + string.Join("\n", deletion.Usages.Take(20)));
			CheckMayWrite("Deleting a view");
			await DeleteViewAsync(item, deletion);
			var lines = new List<string> { item.Id + " is deleted, undo_task cannot bring it back. Deleted files:" };
			lines.AddRange(deletion.Changes.Files.Where(f => f.IsDeleted).Select(f => f.Path));
			lines.AddRange(deletion.Changes.Warnings);
			return string.Join("\n", lines);
		}

		/// <summary>The icons of the project of a view: its own ones, its pictures and the stock ones.</summary>
		internal async Task<string> IconsForAgentAsync(string name, string search)
		{
			var opened = FindForAgent(name).Item1;
			var tools = await ToolsForAgentAsync(opened);
			bool Matches(string text) => text.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
			var lines = new List<string> { "Icons of the project, set as \"stock:<name> <size>\":" };
			lines.AddRange(ProjectIcons.List(opened.Document).Where(i => Matches(i.Name)).Select(i => "  " + i.Name + " = " + i.Image));
			var resources = await Task.Run(() => ProjectResources.Load(opened.SteticFile));
			lines.Add("Pictures of the project, set as the value itself:");
			lines.AddRange(resources == null ? new string[0] : resources.Images.Where(i => Matches(i.Name)).Select(i => "  " + i.Value).Take(100));
			var drawn = await renderer.RenderAsync(new RenderRequest { SteticFile = opened.SteticFile, View = "", IconSize = "Menu", Libraries = tools.Libraries ?? new string[0] });
			if(drawn.Error.Length > 0)
				throw new EditException(drawn.Error);
			lines.Add("Stock icons, set as \"stock:<name> <size>\" with a size Menu, SmallToolbar, LargeToolbar, Button, Dnd or Dialog:");
			lines.Add("  " + string.Join(", ", drawn.Icons.Keys.Where(Matches).OrderBy(k => k, StringComparer.Ordinal)));
			return string.Join("\n", lines);
		}

		internal async Task<string> EditIconsForAgentAsync(string view, string action, Func<string, string> argument)
		{
			CheckMayWrite("Changing the icons");
			var opened = FindForAgent(view).Item1;
			string file = opened.SteticFile;
			if(action == "add_picture") {
				string picture = argument("file");
				if(!Path.IsPathRooted(picture) || !File.Exists(picture) || IconItem.Decode(() => File.ReadAllBytes(picture)) == null)
					throw new EditException("Pass the full path of a picture file");
				var resources = ProjectResources.Load(file) ?? throw new EditException("There is no csproj file next to the gtk-gui folder");
				var added = resources.Add(picture, argument("folder").Trim().Length > 0 ? argument("folder").Trim() : "icons");
				return "The picture is in " + Path.GetFileName(resources.ProjectFile) + " as " + added.Value + ". The program sees it after a build";
			}
			string name = argument("name");
			if(action == "rename" || action == "delete") {
				// The unsaved changes may use the icon too
				var users = ProjectIcons.Users(opened.Document, name);
				if(users.Count > 0)
					throw new EditException("The icon " + name + " is used in " + string.Join(", ", users.Take(10)));
			}
			var changes = action == "add" ? ProjectIcons.Add(file, name, argument("image"))
				: action == "rename" ? ProjectIcons.Rename(file, name, argument("new_name"))
				: action == "delete" ? ProjectIcons.Delete(file, name)
				: throw new EditException("the argument action must be add, rename, delete or add_picture");
			await ChangeIconsAsync(opened, changes);
			return "Written to disk: " + string.Join(", ", changes.Files.Where(f => f.IsChanged).Select(f => f.Path)) + (changes.Warnings.Count > 0 ? "\n" + string.Join("\n", changes.Warnings) : "");
		}

		internal const string PermissionText = "Let agents write files: save, create, rename and delete views";

		/// <summary>Creates a view on disk at once and opens its tab. The user goes on looking at the same view.</summary>
		internal async Task CreateForAgentAsync(OpenedProject opened, NewView view)
		{
			CheckMayWrite("Creating views");
			await ToolsForAgentAsync(opened);
			if(view.FindProblem(opened.Document) is string problem)
				throw new EditException(problem);
			if(!await CreateAsync(opened, view))
				throw new EditException("The files of " + view.Id + " are created, but the project could not be read again: " + (opened.Conflicts.Count > 0 ? "changed both here and on disk: " + string.Join(", ", opened.Conflicts) : Error) + ". Ask the user to look at the designer");
			await OpenForAgentAsync(opened, view.Id);
			UpdateTabs();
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

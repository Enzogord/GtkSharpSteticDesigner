using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>A view whose elements or event handlers have new names, and what that changes in the code written by hand.</summary>
	public sealed class MemberChanges
	{
		internal OpenedProject Project;
		public string Id { get; internal set; }
		public IReadOnlyList<KeyValuePair<string, string>> Members { get; internal set; }
		/// <summary>Null if the changes could not be found.</summary>
		public ChangeSet Changes { get; internal set; }
		/// <summary>Why they could not be found, empty if they were.</summary>
		public string Problem { get; internal set; } = "";
	}

	/// <summary>New names of views, elements and event handlers, together with the code that uses them.</summary>
	public sealed partial class DesignerModel
	{
		/// <summary>New names of views and the previous ones. The libraries have the previous names until they are built.</summary>
		private readonly ConcurrentDictionary<string, string> renamedViews = new ConcurrentDictionary<string, string>();

		/// <summary>The compiler that finds names in the code.</summary>
		public CodeRenamer Renamer { get; set; } = new CodeRenamer(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rename", "stetic-rename.exe"));

		private TypeCatalog OpenCatalog(string file, SteticSolution owner)
		{
			var types = openCatalog(file, owner);
			types.Renamed = renamedViews;
			types.Settings = DesignSettings.Read(file);
			return types;
		}

		#region Views

		/// <summary>The row of the same view after its project has been read again.</summary>
		public ViewItem FindItem(ViewItem item) => projects.Contains(item.Project) ? item.Project.Items.FirstOrDefault(i => i.Id == item.Id) : null;

		public ViewRename NewRename(ViewItem item, string name, string space = null) => new ViewRename(solution, SteticFiles, item.Project.SteticFile, item.Id, name, space);

		/// <summary>The view and the views that contain it, if they have unsaved changes: the new name is written into their saved markup.</summary>
		public IReadOnlyList<string> UnsavedForRename(ViewItem item)
		{
			bool Contains(string markup) => markup.Contains("\"" + item.Id + "\"");
			return projects.SelectMany(p => p.Modified.Where(id => p == item.Project && id == item.Id || p.Document.FindView(id) is SteticView view && (Contains(view.SavedMarkup) || Contains(view.Element.OuterXml)))).ToList();
		}

		public Task<ChangeSet> FindRenameAsync(ViewRename rename, CancellationToken cancel = default) => rename.FindAsync(Renamer, cancel);

		/// <summary>Writes the found changes to disk and goes on with the new name. Throws an exception if nothing has been written.</summary>
		public async Task RenameViewAsync(ViewItem item, ViewRename rename, ChangeSet changes)
		{
			var opened = item.Project;
			await writing.WaitAsync();
			try {
				var unsaved = UnsavedForRename(item);
				if(unsaved.Count > 0)
					throw new EditException("Save the changes first: " + string.Join(", ", unsaved));
				if(!projects.Contains(opened) || rename.FindProblem(opened.Document) != null)
					throw new EditException("The project has changed meanwhile");
				var written = Task.Run(() => changes.Write());
				creation = written;
				await written;
			} finally {
				writing.Release();
			}
			renamedViews[rename.NewId] = rename.Id;
			foreach(var other in projects) {
				other.Accepted?.Remove(rename.Id);
				other.Current?.Remove(rename.Id);
				other.Agreed.Remove(rename.Id);
			}
			var places = history.Reverse().Select(h => h.Item1 == opened && h.Item2 == rename.Id ? Tuple.Create(h.Item1, rename.NewId, h.Item3 == rename.Id ? rename.NewId : h.Item3) : h).ToList();
			history.Clear();
			foreach(var place in places)
				history.Push(place);
			foreach(var other in projects.Where(p => changes.Files.Any(f => f.Path.Equals(p.SteticFile, StringComparison.OrdinalIgnoreCase))).ToList()) {
				if(!await ReloadAsync(other))
					continue;
				// The list of controls comes from the markup
				if(other.Ready is Tools old) {
					var copy = SteticDocument.Parse(other.Document.SavedBytes());
					var fresh = new Tools { Catalog = old.Catalog, Libraries = old.Libraries, Conventions = await Task.Run(() => new Conventions(copy, old.Catalog)) };
					if(other.Ready == old) {
						other.Tools = Task.FromResult(fresh);
						UseTools(other, fresh);
					}
				}
			}
			if(!Matches(rename.NewId, search))
				Search = "";
			Changed(nameof(Palette));
			UpdateDetails();
			await RefreshMarksAsync();
		}

		public Task<ViewDeletion> FindDeletionAsync(ViewItem item, CancellationToken cancel = default) =>
			ViewDeletion.FindAsync(Renamer, solution, projects.ToDictionary(p => p.SteticFile, p => p.Document), item.Project.SteticFile, item.Id, cancel);

		/// <summary>Deletes the files of the view and takes it out of the markup and the projects. Undo cannot bring it back.</summary>
		public async Task DeleteViewAsync(ViewItem item, ViewDeletion deletion)
		{
			var opened = item.Project;
			await writing.WaitAsync();
			try {
				var unsaved = UnsavedForRename(item);
				if(unsaved.Count > 0)
					throw new EditException("Save the changes first: " + string.Join(", ", unsaved));
				if(deletion.Usages.Count > 0)
					throw new EditException("The view is used");
				if(!projects.Contains(opened))
					throw new EditException("The project has changed meanwhile");
				var written = Task.Run(() => deletion.Changes.Write());
				creation = written;
				await written;
			} finally {
				writing.Release();
			}
			opened.Accepted?.Remove(item.Id);
			opened.Current?.Remove(item.Id);
			opened.Agreed.Remove(item.Id);
			opened.Editors.Remove(item.Id);
			var places = history.Reverse().Where(h => !(h.Item1 == opened && h.Item2 == item.Id)).ToList();
			history.Clear();
			foreach(var place in places)
				history.Push(place);
			await ReloadAsync(opened);
			Changed(nameof(Palette));
			UpdateDetails();
			await RefreshMarksAsync();
		}

		#endregion

		#region Elements and event handlers

		private IEnumerable<MemberChanges> RenamedMembers => projects.SelectMany(p => p.Modified.Where(id => p.Editors.ContainsKey(id) && p.Document.FindView(id) != null)
			.Select(id => new MemberChanges { Project = p, Id = id, Members = p.Editors[id].RenamedMembers })).Where(m => m.Members.Count > 0);

		/// <summary>Views with new names of elements that the code written by hand uses: among all of them, or only the given one.</summary>
		public async Task<IReadOnlyList<MemberChanges>> FindRenamedMembersAsync(ViewItem view = null)
		{
			var all = RenamedMembers.Where(m => IsSaved(m.Project, m.Id, view)).ToList();
			var used = await Task.Run(() => all.AsParallel().AsOrdered().Where(m => {
				try {
					return MemberRename.IsUsed(m.Project.SteticFile, m.Id, m.Members.Select(n => n.Key));
				} catch(Exception ex) when(ex is EditException || IsFileProblem(ex)) {
					// Saving works also without the project of the markup
					return false;
				}
			}).ToList());
			return used;
		}

		/// <summary>Finds what the new names change in the code. Nothing is written.</summary>
		public async Task FindChangesAsync(IEnumerable<MemberChanges> views, CancellationToken cancel = default)
		{
			foreach(var view in views) {
				try {
					view.Changes = await MemberRename.FindAsync(Renamer, solution, view.Project.SteticFile, view.Id, view.Members, cancel);
				} catch(Exception ex) when(ex is EditException || IsFileProblem(ex)) {
					view.Problem = ex.Message;
				}
			}
		}

		/// <summary>The names may have changed again while the user was looking at the list.</summary>
		private void CheckActual(IEnumerable<MemberChanges> renames)
		{
			var now = RenamedMembers.ToList();
			foreach(var rename in renames)
				if(rename.Changes == null || now.FirstOrDefault(n => n.Project == rename.Project && n.Id == rename.Id)?.Members.SequenceEqual(rename.Members) != true)
					throw new EditException("the names of " + rename.Id + " have changed meanwhile, save again");
		}

		#endregion
	}
}

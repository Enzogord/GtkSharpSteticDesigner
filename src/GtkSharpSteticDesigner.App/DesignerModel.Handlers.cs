using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The methods that handle the events: they are created in the code written by hand and found there.</summary>
	public sealed partial class DesignerModel
	{
		/// <summary>What the designer has done with the code written by hand.</summary>
		public string Notice { get; private set; } = "";

		public void ClearNotice() => SetNotice(new string[0]);

		private void SetNotice(IReadOnlyCollection<string> lines)
		{
			string text = string.Join("\n", lines);
			if(Notice == text)
				return;
			Notice = text;
			Changed(nameof(Notice));
		}

		/// <summary>Adds the methods for the signals connected since the last save and tells about the disconnected ones.</summary>
		private async Task WriteHandlersAsync(OpenedProject opened, IEnumerable<string> views, TypeCatalog types, Stack<Action> undo, List<string> notices)
		{
			foreach(var id in views) {
				var view = opened.Document.FindView(id);
				if(view == null)
					continue;
				var markup = new XmlDocument();
				markup.LoadXml(view.SavedMarkup);
				var before = EventHandlers.Of(markup.DocumentElement, types).Select(h => h.Key).ToList();
				var after = EventHandlers.Of(view.Element, types);
				var added = after.Where(h => !before.Contains(h.Key)).ToList();
				var removed = before.Where(n => after.All(h => h.Key != n)).ToList();
				if(added.Count == 0 && removed.Count == 0)
					continue;
				try {
					var missing = await Task.Run(() => EventHandlers.FindWithoutMethod(opened.SteticFile, id, added.Select(h => h.Key)));
					if(missing.Count > 0) {
						var found = await EventHandlers.FindAsync(Renamer, solution, opened.SteticFile, id, added.Where(h => missing.Contains(h.Key)));
						WriteHandlers(found, undo, notices);
					}
					var left = await Task.Run(() => removed.Except(EventHandlers.FindWithoutMethod(opened.SteticFile, id, removed)).ToList());
					if(left.Count > 0 && ProjectResources.FindProjectFile(opened.SteticFile) != null)
						notices.Add("No longer connected, the methods stay in the code of " + id + ": " + string.Join(", ", left));
				} catch(Exception ex) when(ex is EditException || IsFileProblem(ex)) {
					// The markup and the generated code are saved anyway
					notices.Add("The methods of " + id + " were not added: " + ex.Message);
				}
			}
		}

		private static void WriteHandlers(Tuple<ChangeSet, IReadOnlyList<HandlerPlace>> found, Stack<Action> undo, List<string> notices)
		{
			if(found.Item1.IsEmpty)
				return;
			var written = found.Item1.Write();
			undo?.Push(written);
			foreach(var file in found.Item2.Where(p => p.IsNew).GroupBy(p => p.Path))
				notices.Add("Added to " + Path.GetFileName(file.Key) + ": " + string.Join(", ", file.Select(p => p.Name)));
		}

		/// <summary>
		/// The method of an event of the selected element. A missing one is created in the code right away. Null if there is nothing to show.
		/// </summary>
		public async Task<HandlerPlace> FindHandlerAsync(DetailRow row)
		{
			if(Selected == null || Root == null || ready == null || row.Entry.Group != PropertyGroup.Event || row.Entry.Value.Length == 0)
				return null;
			var opened = project;
			string id = Root.Id, handler = row.Entry.Value;
			string args = Selected.Item == null ? ready.Catalog.FindEventArgs(Selected.Type, row.Entry.Name) : row.Entry.Name == "Changed" ? "Gtk.ChangedArgs" : "System.EventArgs";
			HandlerPlace place = null;
			await writing.WaitAsync();
			try {
				var found = await EventHandlers.FindAsync(Renamer, solution, opened.SteticFile, id, new[] { new KeyValuePair<string, string>(handler, args) });
				var notices = new List<string>();
				WriteHandlers(found, null, notices);
				SetNotice(notices);
				place = found.Item2.FirstOrDefault();
				if(place != null && place.Path.Length == 0)
					SetNotice(new[] { handler + " is in a library, its code is not here" });
			} catch(Exception ex) when(ex is EditException || IsFileProblem(ex)) {
				Fail(ex.Message);
			} finally {
				writing.Release();
			}
			MarkHandlers();
			return place;
		}

		/// <summary>The hand written code of a view. Null and an error if it is not found.</summary>
		public async Task<HandlerPlace> FindClassAsync(ViewItem item)
		{
			string file = item.Project.SteticFile, id = item.Id;
			try {
				var place = await Task.Run(() => EventHandlers.FindClass(file, id));
				if(place == null)
					Fail("The class " + id + " is not found in the code of the project");
				return place;
			} catch(Exception ex) when(ex is EditException || ex is System.Xml.XmlException || IsFileProblem(ex)) {
				Fail(ex.Message);
				return null;
			}
		}

		/// <summary>Marks the events whose method is not in the code. The files are read in the background.</summary>
		private async void MarkHandlers()
		{
			var rows = Details.Where(r => r.CanOpenHandler).ToList();
			if(rows.Count == 0 || project == null || Root == null)
				return;
			string file = project.SteticFile, id = Root.Id;
			var names = rows.Select(r => r.Entry.Value).ToList();
			try {
				var missing = await Task.Run(() => EventHandlers.FindWithoutMethod(file, id, names));
				foreach(var row in rows)
					row.IsWithoutMethod = missing.Contains(row.Entry.Value);
			} catch(Exception ex) when(ex is EditException || IsFileProblem(ex)) {
				// Without the project of the markup there is nothing to mark
			}
		}
	}
}

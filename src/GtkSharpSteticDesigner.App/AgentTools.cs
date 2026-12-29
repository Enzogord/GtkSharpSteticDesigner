using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public sealed class AgentAnswer
	{
		public string Text = "";
		public byte[] Png;
		public bool IsError;
	}

	/// <summary>Runs the calls of an agent. The names and the arguments are described for the agent in ToolList of stetic-mcp. Used in the thread of the window.</summary>
	internal sealed partial class AgentTools
	{
		private const int MaxText = 60000;
		private readonly DesignerModel model;

		public AgentTools(DesignerModel model) => this.model = model;

		/// <summary>The window waits for an answer of the user, so nothing may be changed under the question.</summary>
		public Func<bool> IsUserAsked { get; set; } = () => false;

		public async Task<AgentAnswer> CallAsync(string tool, IDictionary<string, object> arguments)
		{
			try {
				var answer = await RunAsync(tool, new Arguments(arguments));
				if(answer.Text.Length > MaxText)
					answer.Text = answer.Text.Substring(0, MaxText) + "\n... the rest is cut, the whole text has " + answer.Text.Length + " characters";
				return answer;
			} catch(Exception ex) {
				// Whatever happens to a call of the agent must not disturb the user
				bool isExpected = ex is EditException || ex is GenerationException || ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidDataException;
				return new AgentAnswer { IsError = true, Text = isExpected ? ex.Message : "Unexpected error: " + ex.GetType().Name + ": " + ex.Message };
			}
		}

		private async Task<AgentAnswer> RunAsync(string tool, Arguments a)
		{
			switch(tool) {
				case "get_status": return Text(Status());
				case "list_views":
					await model.FreshMarksAsync();
					return Text(Views(a.Text("search", ""), a.Flag("unsaved")));
				case "list_icons": return Text(await model.IconsForAgentAsync(a.Text("view"), a.Text("search", "")));
				case "get_structure": return Text(Structure(a.Text("view")));
				case "get_properties": return Text(await PropertiesAsync(a.Text("view"), a.Text("element", ""), a.Flag("all")));
				case "get_markup": return Text(MarkupOf(a.Text("view"), a.Text("element", ""), a.Flag("changes")));
				case "get_code": return Text(await CodeAsync(a.Text("view"), a.Flag("changes")));
				case "get_picture": return await PictureAsync(a.Text("view"), a.Text("element", ""), a.Flag("hidden"), a.Flag("empty_slots"), PreviewSet(a.Text("data", "")));
				case "list_controls": return Text(await ControlsAsync(a.Text("view"), a.Text("search", "")));
				case "show_view": return Text(await ShowAsync(a.Text("view"), a.Text("element", ""), PreviewSet(a.Text("preview", ""))));
			}
			if(IsUserAsked())
				throw new EditException("Nothing is changed: the designer is waiting for the user to answer a question. Repeat the call later");
			switch(tool) {
				case "edit_view": return Text(await EditAsync(a.Text("view"), a.Text("task"), a.List("operations")));
				case "create_view": return Text(await CreateAsync(a));
				case "undo_task":
					await model.UndoForAgentAsync(a.Text("view"));
					return Text("The last task is undone");
				case "redo_task":
					await model.RedoForAgentAsync(a.Text("view"));
					return Text("The undone task is made again");
				case "update_code": return Text(string.Join("\n", await model.UpdateCodeForAgentAsync(a.Names("views"))));
				case "rename_view": return Text(await model.RenameForAgentAsync(a.Text("view"), a.Text("new_name", ""), a.Has("namespace") ? a.Text("namespace") : null));
				case "delete_view": return Text(await model.DeleteForAgentAsync(a.Text("view")));
				case "edit_icons": return Text(await model.EditIconsForAgentAsync(a.Text("view"), a.Text("action"), name => a.Text(name, "")));
				case "save": return Text("Saved: " + string.Join(", ", await model.SaveForAgentAsync()));
				default: throw new EditException("Unknown tool " + tool);
			}
		}

		private static AgentAnswer Text(string text) => new AgentAnswer { Text = text };

		private async Task<string> CreateAsync(Arguments a)
		{
			if(model.OpenedFile == null)
				throw new EditException("Nothing is open in the designer. Ask the user to open a solution or a project");
			string name = a.Text("project", ""), names = string.Join(", ", model.Projects.Select(p => p.Name));
			if(name.Length == 0 && model.Projects.Count > 1)
				throw new EditException("the argument project is missing. Projects: " + names);
			var found = model.Projects.Where(p => name.Length == 0 || p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
			if(found.Count != 1)
				throw new EditException((found.Count == 0 ? "There is no project " : "There are several projects ") + name + ". Projects: " + names);
			var kinds = new Dictionary<string, ViewKind> { ["widget"] = ViewKind.Widget, ["dialog"] = ViewKind.Dialog, ["window"] = ViewKind.Window };
			if(!kinds.TryGetValue(a.Text("kind"), out var kind))
				throw new EditException("the argument kind must be widget, dialog or window");
			string folder = a.Text("folder", "");
			var classes = new ProjectClasses(found[0].SteticFile);
			var view = new NewView(classes, kind, a.Text("name"), folder, a.Text("namespace", classes.NamespaceOf(folder.Trim())));
			await model.CreateForAgentAsync(found[0], view);
			return "Created " + view.Id + " in " + found[0].Name + ". Written to disk:\n" + view.ClassFile + "\n" + view.CodeFile + "\nand the lines about them in gui.stetic and " + Path.GetFileName(classes.ProjectFile)
				+ "\nThe first file is written by hand from now on, for example its handlers. Fill the view with edit_view";
		}

		#region Reading

		private string Status()
		{
			var text = new StringBuilder();
			text.AppendLine("Open: " + (model.OpenedFile ?? "nothing, ask the user to open a solution or a project"));
			if(model.OpenedFile == null)
				return text.ToString();
			foreach(var opened in model.Projects)
				text.AppendLine("Project " + opened.Name + ": " + opened.Document.Views.Count + " views, " + opened.SteticFile);
			text.AppendLine("The user looks at: " + (model.CurrentView ?? "no view") + (model.Selected == null ? "" : ", selected element: " + model.Selected.Id));
			if(model.Tabs.Count > 0)
				text.AppendLine("Open tabs: " + string.Join(", ", model.Tabs.Select(t => t.Id)));
			text.AppendLine("Unsaved views: " + (model.IsModified ? string.Join(", ", model.ModifiedViews) : "none") + (model.AgentViews.Count > 0 ? " (changed by an agent: " + string.Join(", ", model.AgentViews) + ")" : ""));
			if(model.Conflicts.Count > 0)
				text.AppendLine("Changed both here and on disk: " + string.Join(", ", model.Conflicts));
			if(model.ChangedOnDisk.Length > 0)
				text.AppendLine(model.ChangedOnDisk + " The user has to press Reload");
			text.AppendLine("Saving and creating views by an agent: " + (model.AgentMaySave ? "allowed" : "not allowed, the user does it"));
			return text.ToString();
		}

		private string Views(string search, bool unsaved)
		{
			if(model.OpenedFile == null)
				return Status();
			var parts = search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			var found = model.Projects.SelectMany(p => p.Items).Where(i => (!unsaved || i.IsModified) && parts.All(s => i.Id.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
			return found.Count == 0 ? "No views found" : string.Join("\n", found.Select(i => i.Id + " (" + i.Project.Name + ")" + (i.IsModified ? " unsaved" : "") + (i.IsMismatched ? " code differs from markup" : "")
				+ (i.Git == GitState.None ? "" : " git: " + i.Git.ToString().ToLowerInvariant())));
		}

		private string Structure(string name)
		{
			var view = model.FindForAgent(name).Item2;
			var text = new StringBuilder();
			void Add(ElementNode node, int depth)
			{
				text.Append(' ', depth * 2).Append(node.Id);
				if(node.IsEmpty)
					text.Append(": ").Append(node.IsNewButton ? "place for the first button" : node.Caption.StartsWith("empty") ? node.Caption : "empty");
				else if(node.Item != null)
					text.Append(": ").Append(node.Item.IsSeparator ? "separator" : node.Type + " " + node.Caption);
				else
					text.Append(": ").Append(node.Type);
				string shown = node.Markup?.Value("LabelProp") ?? node.Markup?.Value("Label") ?? node.Markup?.Value("Title");
				if(!string.IsNullOrEmpty(shown))
					text.Append(' ').Append(Quote(shown));
				// The program itself shows a view, so its root is always marked as invisible
				text.Append(node.IsHidden && depth > 0 ? " hidden" : "").Append('\n');
				foreach(var child in node.Children)
					Add(child, depth + 1);
			}
			Add(ElementNode.From(view.Element, true), 0);
			return text.ToString();
		}

		private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n") + "\"";

		private static ElementNode Node(SteticView view, string element)
		{
			var root = ElementNode.From(view.Element, true);
			return element.Length == 0 ? root : root.All().FirstOrDefault(n => n.Id == element) ?? throw new EditException("There is no element " + element + " in " + view.Id + ". Use get_structure to see the elements");
		}

		private async Task<string> PropertiesAsync(string name, string element, bool all)
		{
			var opened = model.FindForAgent(name).Item1;
			var tools = await model.ToolsForAgentAsync(opened);
			var node = Node(model.FindForAgent(name).Item2, element);
			if(node.IsEmpty)
				return node.Id + " is an empty slot of " + EmptySlot.ContainerOf(node.Id) + ", it has no properties";
			var defaults = node.Item != null ? null : await model.DefaultsForAgentAsync(opened, node.Type);
			// The view may have been changed while the defaults were being read
			node = Node(model.FindForAgent(name).Item2, element);
			var entries = node.Item != null ? PropertyList.Describe(node.Item) : PropertyList.Describe(node.Markup, element.Length == 0 || element == model.FindForAgent(name).Item2.Id, tools.Catalog, tools.Conventions, defaults);
			var text = new StringBuilder();
			foreach(var group in entries.Where(e => all || e.IsUsual).GroupBy(e => e.Group)) {
				text.AppendLine(group.Key == PropertyGroup.Element ? "Element" : group.Key == PropertyGroup.Property ? "Properties" : group.Key == PropertyGroup.Packing ? "Packing" : "Events");
				foreach(var entry in group)
					text.AppendLine("  " + entry.Name + " = " + (entry.IsSet || entry.Value.Length > 0 ? Quote(entry.Value) : "") + (entry.IsSet ? "" : " (not set)") + (entry.IsReadOnly ? " (read only)" : "")
						+ ((entry.Kind == PropertyKind.Choice || entry.Kind == PropertyKind.Flags) && entry.Options.Count > 0 ? " [" + string.Join(", ", entry.Options.Take(30)) + "]" : entry.Kind == PropertyKind.Flag ? " [True, False]" : ""));
			}
			return text + (all ? "" : "Rarely used properties and events are not shown, pass all to see them\n");
		}

		private string MarkupOf(string name, string element, bool changes)
		{
			var view = model.FindForAgent(name).Item2;
			if(changes)
				return Changes(view.SavedMarkup, view.Element.OuterXml, null, "The markup has no unsaved changes");
			var node = Node(view, element);
			return node.Markup?.OuterXml ?? throw new EditException(element + " has no markup of its own");
		}

		private async Task<string> CodeAsync(string name, bool changes)
		{
			var opened = model.FindForAgent(name).Item1;
			var tools = await model.ToolsForAgentAsync(opened);
			var view = model.FindForAgent(name).Item2;
			string code = ViewCodeGenerator.Generate(view.Element, tools.Catalog).Code;
			if(!changes)
				return code;
			string file = DesignerModel.CodeFile(opened, view.Id);
			return !File.Exists(file) ? "There is no code file, saving creates " + file : Changes(File.ReadAllText(file), code, DesignerModel.CodeLineKey, "The code file will not change");
		}

		/// <summary>Changed lines with two lines around them.</summary>
		private static string Changes(string before, string after, Func<string, string> key, string none)
		{
			const int around = 2;
			var lines = LineDiff.Compare(before, after, key);
			var changed = Enumerable.Range(0, lines.Count).Where(i => lines[i].Change != LineChange.Same).ToList();
			if(changed.Count == 0)
				return none;
			var shown = new SortedSet<int>(changed.SelectMany(i => Enumerable.Range(i - around, around * 2 + 1)).Where(i => i >= 0 && i < lines.Count));
			var text = new StringBuilder();
			int last = -1;
			foreach(int i in shown) {
				if(i != last + 1)
					text.AppendLine("...");
				text.AppendLine(lines[i].ToString().TrimEnd());
				last = i;
			}
			return text.ToString();
		}

		private static string PreviewSet(string name)
		{
			var sets = new Dictionary<string, string> { [""] = "", ["usual"] = PreviewSets.Usual, ["long"] = PreviewSets.LongTexts, ["empty"] = PreviewSets.Empty, ["everything"] = PreviewSets.Everything };
			return sets.TryGetValue(name, out var set) ? set : throw new EditException("The data is usual, long, empty or everything");
		}

		private async Task<AgentAnswer> PictureAsync(string name, string element, bool hidden, bool empty, string preview)
		{
			var view = model.FindForAgent(name).Item2;
			if(element.Length > 0)
				Node(view, element);
			var picture = await model.DrawForAgentAsync(name, element, hidden, empty, preview);
			if(picture.Error.Length > 0 || picture.Png.Length == 0)
				throw new EditException("The view cannot be drawn: " + picture.Error);
			var text = view.Id + ", " + picture.Width + "x" + picture.Height;
			if(element.Length > 0) {
				var bounds = picture.Elements.Where(e => e.Id == element).ToList();
				text += bounds.Count == 0 ? "\n" + element + " is not visible" : "\n" + element + " is at " + bounds[0].X + "," + bounds[0].Y + ", " + bounds[0].Width + "x" + bounds[0].Height;
			}
			return new AgentAnswer { Text = string.Join("\n", new[] { text }.Concat(picture.Problems)), Png = picture.Png };
		}

		private async Task<string> ControlsAsync(string name, string search)
		{
			const int limit = 300;
			var opened = model.FindForAgent(name).Item1;
			var found = model.ControlsOf(opened, await model.ToolsForAgentAsync(opened)).Where(t => t.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
			return found.Count == 0 ? "No controls found" : string.Join("\n", found.Take(limit)) + (found.Count > limit ? "\n... " + (found.Count - limit) + " more, narrow the search" : "");
		}

		/// <summary>Where the windows of previews appear, tests put them off the screen.</summary>
		internal int PreviewLeft { get; set; } = int.MinValue;

		private async Task<string> ShowAsync(string name, string element, string preview)
		{
			var found = model.FindForAgent(name);
			if(element.Length > 0)
				Node(found.Item2, element);
			if(model.CurrentView != found.Item2.Id)
				await model.ShowAsync(found.Item2.Id);
			if(element.Length > 0)
				await model.SelectAsync(element);
			if(preview.Length > 0) {
				await model.PreviewAsync(preview, PreviewLeft);
				if(!model.IsPreviewShown)
					throw new EditException("The preview was not shown: " + model.Error);
			}
			return (preview.Length > 0 ? "A preview window is open. " : "") + "The user sees " + found.Item2.Id + (element.Length > 0 ? ", " + element + " is selected" : "");
		}

		#endregion

		#region Editing

		private async Task<string> EditAsync(string view, string task, IReadOnlyList<Arguments> operations)
		{
			if(operations.Count == 0)
				throw new EditException("There are no operations");
			// Whether a value is the control's own one is known only for the types whose defaults are read
			var opened = model.FindForAgent(view).Item1;
			await model.ToolsForAgentAsync(opened);
			var root = ElementNode.From(model.FindForAgent(view).Item2.Element, false);
			foreach(var type in operations.Where(o => o.Text("op", "") == "set").Select(o => root.All().FirstOrDefault(n => n.Id == o.Text("element", "") && n.Item == null)?.Type).Where(t => t != null).Distinct())
				await model.DefaultsForAgentAsync(opened, type);

			var results = await model.EditForAgentAsync(view, task, (editor, tools, defaults) => {
				var done = new List<string>();
				foreach(var operation in operations) {
					string kind = operation.Text("op", "?");
					try {
						string id = Apply(editor, kind, operation, defaults, (element, group, name, value) => Check(editor, tools, element, group, name, value),
							(from, element) => from.Length == 0 ? editor.Copy(element) : CopyFrom(from, element, tools));
						operation.CheckUsed();
						if(id != null)
							done.Add((done.Count + 1) + ". " + kind + ": " + id);
						else
							done.Add((done.Count + 1) + ". " + kind + ": done");
					} catch(EditException ex) {
						throw new EditException("Nothing is changed. Operation " + (done.Count + 1) + " (" + kind + "): " + ex.Message);
					}
				}
				return done;
			});
			return string.Join("\n", results) + "\nThe edits are not saved yet. The user undoes the task in one step";
		}

		private string CopyFrom(string view, string element, Tools tools)
		{
			var found = model.FindForAgent(view);
			return new ViewEditor(found.Item1.Document, found.Item2, tools.Catalog, tools.Conventions).Copy(element);
		}

		/// <summary>The editor trusts the names and the values of the property editor of the window, but an agent can be mistaken.</summary>
		private static void Check(ViewEditor editor, Tools tools, string element, PropertyGroup group, string name, string value)
		{
			var markup = editor.Find(element);
			IReadOnlyList<PropertyEntry> entries;
			if(BarItem.IsItem(element))
				entries = PropertyList.Describe(BarItem.All(editor.Find(BarItem.BarOf(element))).First(i => i.Id == element));
			else
				entries = PropertyList.Describe(markup, (markup.ParentNode as XmlElement)?.LocalName == "stetic-interface", tools.Catalog, tools.Conventions);
			var entry = entries.FirstOrDefault(e => e.Group == group && e.Name == name);
			if(entry == null)
				throw new EditException(element + " has no " + (group == PropertyGroup.Event ? "event " : group == PropertyGroup.Packing ? "packing property " : "property ") + name + ". Use get_properties with all to see what it has");
			if(value != null && PropertyList.FindProblem(entry, value) is string problem)
				throw new EditException(problem);
		}

		/// <summary>Returns the name of the element the operation has created or renamed.</summary>
		private static string Apply(ViewEditor editor, string kind, Arguments a, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> defaults, Action<string, PropertyGroup, string, string> check, Func<string, string, string> copy)
		{
			string Named(string id)
			{
				string name = a.Text("new_name", "");
				if(name.Length == 0)
					return id;
				editor.Rename(id, name);
				return BarItem.IsItem(id) ? id : name;
			}
			switch(kind) {
				case "copy": return Named(editor.Paste(copy(a.Text("from", ""), a.Text("element")), a.Text("target"), a.Place()));
				case "add": return Named(editor.Add(a.Text("type"), a.Text("target"), a.Place()));
				case "add_toolbar_button": return Named(editor.AddBarItem(a.Text("target"), false));
				case "add_toolbar_separator": return editor.AddBarItem(a.Text("target"), true);
				case "add_menu_item": return Named(editor.AddBarItem(a.Text("target"), false, a.Text("place", "auto") == "inside", a.Has("value") ? a.Text("value") : null));
				case "add_menu_separator": return editor.AddBarItem(a.Text("target"), true, a.Text("place", "auto") == "inside");
				case "set_action_group":
					editor.SetActionGroup(a.Text("element"), a.Text("value"));
					return null;
				case "add_empty_slot": return editor.InsertEmpty(a.Text("target"), a.Place() != Place.Before);
				case "delete":
					editor.Delete(a.Text("element"));
					return null;
				case "delete_page":
					editor.DeletePage(a.Text("target"), a.Number("index"));
					return null;
				case "insert_button": return Named(editor.InsertButton(a.Text("target"), a.Has("element") ? a.Text("element") : null, a.Place() != Place.Before));
				case "move": return editor.Move(a.Text("element"), a.Text("target"), a.Place());
				case "move_by": return editor.MoveBy(a.Text("element"), a.Number("delta"));
				case "move_to_cell":
					editor.MoveToCell(a.Text("element"), a.Number("row"), a.Number("column"));
					return null;
				case "rename":
					a.Text("new_name");
					return Named(a.Text("element"));
				case "set": {
					string element = a.Text("element"), name = a.Text("name"), value = a.Text("value"), own = null;
					check(element, PropertyGroup.Property, name, value);
					bool isDefault = !BarItem.IsItem(element) && defaults.TryGetValue(editor.Find(element).Class(), out var known) && known.TryGetValue(name, out own) && own == value;
					editor.SetProperty(element, name, value, isDefault);
					return null;
				}
				case "set_translated": {
					bool translated = a.Text("value") == "True";
					if(!translated && a.Text("value") != "False")
						throw new EditException("the value must be True or False");
					editor.SetTranslated(a.Text("element"), a.Text("name"), translated);
					return null;
				}
				case "reset":
					check(a.Text("element"), PropertyGroup.Property, a.Text("name"), null);
					editor.ResetProperty(a.Text("element"), a.Text("name"));
					return null;
				case "set_packing":
					check(a.Text("element"), PropertyGroup.Packing, a.Text("name"), a.Text("value"));
					editor.SetPacking(a.Text("element"), a.Text("name"), a.Text("value"));
					return null;
				case "reset_packing":
					check(a.Text("element"), PropertyGroup.Packing, a.Text("name"), null);
					editor.ResetPacking(a.Text("element"), a.Text("name"));
					return null;
				case "set_handler":
					check(a.Text("element"), PropertyGroup.Event, a.Text("name"), null);
					editor.SetSignal(a.Text("element"), a.Text("name"), a.Text("value"));
					return null;
				case "resize":
					editor.Resize(a.Has("width") ? a.Number("width") : (int?)null, a.Has("height") ? a.Number("height") : (int?)null);
					return null;
				case "insert_row": case "insert_column":
					editor.InsertLine(a.Text("target"), kind == "insert_column", a.Number("index"));
					return null;
				case "delete_row": case "delete_column":
					editor.DeleteLine(a.Text("target"), kind == "delete_column", a.Number("index"));
					return null;
				default: throw new EditException("unknown operation");
			}
		}

		#endregion

		/// <summary>The arguments of a call. A mistyped name is an error, otherwise the agent would think that it has worked.</summary>
		private sealed class Arguments
		{
			private readonly IDictionary<string, object> values;
			private readonly HashSet<string> used = new HashSet<string> { "op" };

			public Arguments(IDictionary<string, object> values) => this.values = values ?? new Dictionary<string, object>();

			public bool Has(string name) => values.TryGetValue(name, out var value) && value != null;

			public string Text(string name, string other = null)
			{
				used.Add(name);
				if(!Has(name))
					return other ?? throw new EditException("the argument " + name + " is missing");
				var value = values[name];
				// Agents pass numbers and flags for the values of properties, the markup has them as text
				return value as string ?? (value is bool flag ? (flag ? "True" : "False") : value is IFormattable number ? number.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
					: throw new EditException("the argument " + name + " must be a text"));
			}

			public bool Flag(string name) => Has(name) && Text(name).Equals("true", StringComparison.OrdinalIgnoreCase);
			public int Number(string name) => int.TryParse(Text(name), out int value) ? value : throw new EditException("the argument " + name + " must be a whole number");
			public Place Place() => Enum.TryParse(Text("place", "auto"), true, out Place place) && Enum.IsDefined(typeof(Place), place) ? place : throw new EditException("the argument place must be auto, inside, before or after");

			public IReadOnlyList<Arguments> List(string name) =>
				Has(name) && values[name] is System.Collections.IEnumerable list && !(values[name] is string) && list.Cast<object>().All(i => i is IDictionary<string, object>)
					? list.Cast<IDictionary<string, object>>().Select(i => new Arguments(i)).ToList() : throw new EditException("the argument " + name + " must be a list of objects");

			public IReadOnlyList<string> Names(string name)
			{
				used.Add(name);
				return Has(name) && values[name] is System.Collections.IEnumerable list && !(values[name] is string) && list.Cast<object>().Any() && list.Cast<object>().All(i => i is string)
					? list.Cast<string>().ToList() : throw new EditException("the argument " + name + " must be a list of names");
			}

			public void CheckUsed()
			{
				var extra = values.Keys.Except(used).ToList();
				if(extra.Count > 0)
					throw new EditException("unknown arguments: " + string.Join(", ", extra));
			}
		}
	}
}

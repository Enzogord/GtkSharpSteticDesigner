using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>
	/// Shows everything that a new name changes before it is written. The name of a view is entered here; new names of elements have been entered
	/// in the properties, and they are shown when the view is saved.
	/// </summary>
	public partial class RenameDialog : Window
	{
		public sealed class Row : INotifyPropertyChanged
		{
			internal FileChange File;
			internal OptionalEdit Option;

			public event PropertyChangedEventHandler PropertyChanged;

			public string Section { get; internal set; }
			public string Title { get; internal set; }
			public string Count { get; internal set; } = "";
			public string Detail { get; internal set; }
			public string Path => File.Path;
			public bool IsOptional => Option != null;

			public bool IsChosen
			{
				get => Option?.IsChosen == true;
				set {
					Option.IsChosen = value;
					PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChosen)));
				}
			}
		}

		private readonly DesignerModel model;
		private readonly ViewItem view;
		private readonly IReadOnlyList<MemberChanges> members;
		private readonly ChangeMarks marks;
		private CancellationTokenSource search;
		private bool writing;
		private ViewRename rename;
		private ChangeSet changes;

		private RenameDialog(DesignerModel model)
		{
			this.model = model;
			InitializeComponent();
			marks = new ChangeMarks(Details, "C#");
		}

		/// <summary>Asks for a new name of a view and renames it.</summary>
		public RenameDialog(DesignerModel model, ViewItem view) : this(model)
		{
			this.view = view;
			Intro.Text = view.Id + "\nThe class, the markup and all code of the opened projects that uses the view get the new name or the new namespace. The files get the new name and stay in their folder.";
			SpaceBox.Text = view.Id.Substring(0, System.Math.Max(0, view.Id.LastIndexOf('.')));
			NameBox.Text = view.Name;
			Check();
		}

		/// <summary>Asks about the code that uses renamed elements and event handlers. The result is true if the view can be saved with Accepted.</summary>
		public RenameDialog(DesignerModel model, IReadOnlyList<MemberChanges> members) : this(model)
		{
			this.members = members;
			Title = "Save";
			Intro.Text = "Elements or event handlers have new names, and saving changes them in the code written by hand too:\n"
				+ string.Join("\n", members.Select(m => m.Id + ": " + string.Join(", ", m.Members.Select(n => n.Key + " is now " + n.Value))));
			NamePanel.Visibility = Visibility.Collapsed;
			PlainButton.Visibility = Visibility.Visible;
			OkButton.Content = "Save";
		}

		/// <summary>The changes to save, null to save without them.</summary>
		public IReadOnlyList<MemberChanges> Accepted { get; private set; }
		public IReadOnlyList<Row> Rows { get; private set; } = new Row[0];

		private async void OnLoaded(object sender, RoutedEventArgs e)
		{
			if(members != null) {
				await FindAsync();
				return;
			}
			NameBox.Focus();
			NameBox.SelectAll();
		}

		private void OnNameChanged(object sender, TextChangedEventArgs e)
		{
			if(view == null)
				return;
			search?.Cancel();
			Show(null);
			Check();
		}

		private void Check()
		{
			rename = model.NewRename(view, NameBox.Text, SpaceBox.Text);
			string problem = rename.FindProblem(view.Project.Document);
			FindButton.IsEnabled = problem == null && search == null;
			FindButton.IsDefault = true;
			OkButton.IsDefault = false;
			// Nothing has been typed yet
			Say(rename.Name.Length == 0 || rename.NewId == rename.Id ? "" : problem);
		}

		private void Say(string problem, string warning = "")
		{
			Message.Text = problem;
			Message.Visibility = string.IsNullOrEmpty(problem) ? Visibility.Collapsed : Visibility.Visible;
			Warning.Text = warning;
			Warning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
		}

		private async void OnFind(object sender, RoutedEventArgs e) => await FindAsync();

		public async Task FindAsync()
		{
			var current = search = new CancellationTokenSource();
			FindButton.IsEnabled = OkButton.IsEnabled = PlainButton.IsEnabled = false;
			Say("");
			Wait(true);
			var wanted = rename;
			ChangeSet found = null;
			string problem = null;
			try {
				if(members == null)
					found = await model.FindRenameAsync(wanted, current.Token);
				else
					await model.FindChangesAsync(members, current.Token);
			} catch(Exception ex) when(IsExpected(ex)) {
				problem = ex.Message;
			} catch(OperationCanceledException) {
				// Another name is being typed, or the window is closed
			}
			search = null;
			Wait(false);
			if(current.IsCancellationRequested) {
				if(members == null)
					Check();
				return;
			}
			PlainButton.IsEnabled = true;
			if(members != null) {
				problem = string.Join("\n", members.Where(m => m.Problem.Length > 0).Select(m => m.Id + ": " + m.Problem));
				if(problem.Length == 0 && members.All(m => m.Changes.IsEmpty && m.Changes.Options.Count == 0)) {
					Accepted = members;
					DialogResult = true;
					return;
				}
				Show(members.Where(m => m.Changes != null).Select(m => m.Changes).ToList(), problem);
				return;
			}
			if(problem != null) {
				FindButton.IsEnabled = true;
				Say(problem);
				return;
			}
			changes = found;
			Show(new[] { found });
			FindButton.IsDefault = false;
			OkButton.IsDefault = OkButton.IsEnabled;
		}

		private void Wait(bool waits)
		{
			Waiting.Visibility = waits ? Visibility.Visible : Visibility.Collapsed;
			Progress.IsIndeterminate = waits;
		}

		private void Show(IReadOnlyList<ChangeSet> sets, string problem = "")
		{
			sets = sets ?? new ChangeSet[0];
			var files = sets.SelectMany(s => s.Files).Where(f => f.IsChanged).ToList();
			var options = sets.SelectMany(s => s.Options).ToList();
			string changed = "Changed files: " + files.Count, other = "The old name in texts and comments, selected places are changed too: " + options.Count;
			Rows = files.OrderBy(f => f.NewPath == f.Path).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(f => new Row {
				File = f, Section = changed, Title = Path.GetFileName(f.Path) + (f.NewPath == f.Path ? "" : ", new name " + Path.GetFileName(f.NewPath)),
				Count = f.Count == 0 ? "" : "changes: " + f.Count, Detail = Short(Path.GetDirectoryName(f.Path))
			}).Concat(options.Select(o => new Row { File = o.File, Option = o, Section = other, Title = o.Text, Detail = Describe(o.Kind) + ", " + Short(o.File.Path) + ", line " + o.Line })).ToList();
			var shown = new ListCollectionView(Rows.ToList());
			shown.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Section)));
			List.ItemsSource = shown;
			List.SelectedIndex = Rows.Count > 0 ? 0 : -1;
			var errors = sets.SelectMany(s => s.NewErrors).ToList();
			if(errors.Count > 0)
				problem = (problem + "\nWith this name the code does not compile, so nothing will be written:\n" + string.Join("\n", errors.Take(5)) + (errors.Count > 5 ? "\nand " + (errors.Count - 5) + " more" : "")).Trim();
			if(sets.Count > 0)
				Say(problem, string.Join("\n", sets.SelectMany(s => s.Warnings).Concat(files.Count + options.Count > 0 ? new[] { "Save the files that are open in the IDE before you continue." } : new string[0])));
			OkButton.IsEnabled = sets.Count > 0 && problem.Length == 0;
		}

		private static string Describe(MentionKind kind) => kind == MentionKind.Comment ? "Comment" : kind == MentionKind.Text ? "Text" : kind == MentionKind.InactiveCode ? "Code switched off by #if" : "Not recognized by the compiler";

		private string Short(string path)
		{
			string root = Path.GetDirectoryName(model.OpenedFile) + "\\";
			return (path + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(Math.Min(path.Length, root.Length)) : path;
		}

		private void OnSelected(object sender, SelectionChangedEventArgs e)
		{
			var row = List.SelectedItem as Row;
			var lines = row == null ? new DiffLine[0] : row.IsOptional ? new[] { new DiffLine { Text = row.Option.Text, Number = row.Option.Line } } : row.File.Lines;
			marks.SetSyntax(row?.File.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true ? "C#" : "XML");
			Details.Text = string.Join("\n", lines.Select(l => l.Text));
			Details.ScrollToHome();
			marks.Show(lines);
		}

		private void OnListKey(object sender, KeyEventArgs e)
		{
			if(e.Key != Key.Space || !(List.SelectedItem is Row row) || !row.IsOptional)
				return;
			row.IsChosen = !row.IsChosen;
			e.Handled = true;
		}

		private async void OnOk(object sender, RoutedEventArgs e)
		{
			if(members != null) {
				Accepted = members;
				DialogResult = true;
				return;
			}
			await RenameAsync();
		}

		/// <summary>Writes the changes shown. The window stays open if they could not be written.</summary>
		public async Task<bool> RenameAsync()
		{
			writing = true;
			NamePanel.IsEnabled = List.IsEnabled = OkButton.IsEnabled = CancelButton.IsEnabled = false;
			string problem = null;
			try {
				await model.RenameViewAsync(view, rename, changes);
			} catch(Exception ex) when(IsExpected(ex)) {
				problem = "Not renamed: " + ex.Message;
			} finally {
				writing = false;
				NamePanel.IsEnabled = List.IsEnabled = CancelButton.IsEnabled = true;
			}
			if(problem == null) {
				Close();
				return true;
			}
			// The files may have changed, so they have to be read again
			Show(null);
			Check();
			Say(problem);
			return false;
		}

		private void OnPlain(object sender, RoutedEventArgs e) => DialogResult = true;

		private void OnClosing(object sender, CancelEventArgs e)
		{
			e.Cancel = writing;
			if(!writing)
				search?.Cancel();
		}

		private static bool IsExpected(Exception ex) => ex is EditException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException || ex is InvalidDataException || ex is AggregateException;
	}
}

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Read-only text with a search box and marks for unsaved changes.</summary>
	public partial class CodeView : UserControl
	{
		private string saved;
		private Func<string, string> key;
		private LineChange[] changes = new LineChange[0];

		public CodeView()
		{
			InitializeComponent();
			Marks = new ChangeMarks(Box, "XML");
		}

		/// <summary>A name of a built-in highlighting: XML or C#.</summary>
		public string Syntax { set => Marks.SetSyntax(value); }
		public ChangeMarks Marks { get; }

		/// <summary>The number of the first line of the text in its file.</summary>
		public int FirstLine { get => Marks.FirstLine; set => Marks.FirstLine = value; }

		/// <summary>The text without the removed lines.</summary>
		public string Text { get; private set; } = "";

		/// <summary>
		/// Replaces the text and returns whether anything has changed. The scroll position stays, so an edit does not move the text away.
		/// The saved text is compared with it line by line, null means there is nothing to compare with.
		/// </summary>
		public bool Show(string text, string savedText = null, Func<string, string> lineKey = null)
		{
			if(Text == text && saved == savedText)
				return false;
			Text = text;
			saved = savedText;
			key = lineKey;
			Refresh();
			return true;
		}

		private void Refresh()
		{
			var lines = saved == null || saved == Text || ChangesBox.IsChecked != true ? null : LineDiff.Compare(saved, Text, key);
			changes = lines?.Select(l => l.Change).ToArray() ?? new LineChange[0];
			int added = changes.Count(c => c == LineChange.Added), removed = changes.Count(c => c == LineChange.Removed);
			if(added + removed == 0)
				changes = new LineChange[0];
			Summary.Text = ChangesBox.IsChecked != true || saved == null ? "" : added + removed == 0 ? "No changes" : "+" + added + "  -" + removed;
			PreviousButton.IsEnabled = NextButton.IsEnabled = added + removed > 0;

			string shown = lines == null ? Text : string.Join("\n", lines.Select(l => l.Text));
			if(Box.Text != shown) {
				double vertical = Box.VerticalOffset, horizontal = Box.HorizontalOffset;
				Marks.MarkLine(-1);
				Box.Text = shown;
				Box.UpdateLayout();
				Box.ScrollToVerticalOffset(vertical);
				Box.ScrollToHorizontalOffset(horizontal);
			}
			Marks.Show(changes.Length == 0 ? null : lines);
		}

		/// <summary>The position in the box, where removed lines are also shown, for a position in the text.</summary>
		private int Shown(int position)
		{
			if(changes.Length == 0)
				return position;
			int line = Text.Take(position).Count(c => c == '\n'), start = position == 0 ? 0 : Text.LastIndexOf('\n', position - 1) + 1;
			int shown = 0, offset = 0;
			string text = Box.Text;
			while(shown < changes.Length && (changes[shown] == LineChange.Removed || line-- > 0)) {
				offset = text.IndexOf('\n', offset) + 1;
				shown++;
			}
			return offset + position - start;
		}

		/// <summary>Selects a part of the text and scrolls to it.</summary>
		public void Reveal(int start, int length, bool scroll = true)
		{
			int from = Shown(start);
			Select(from, Shown(start + length) - from, scroll);
		}

		private void Select(int start, int length, bool scroll = true)
		{
			Box.Select(start, length);
			// The text of a tab that is just being opened has no lines yet
			if(Box.IsLoaded && Box.ViewportHeight > 0)
				ScrollTo(start, scroll);
			else
				Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => ScrollTo(Box.SelectionStart, scroll)));
		}

		/// <summary>Goes to the next or the previous group of changed lines, going round at the end of the text.</summary>
		public bool GoToChange(bool forward)
		{
			var starts = Enumerable.Range(0, changes.Length).Where(i => changes[i] != LineChange.Same && (i == 0 || changes[i - 1] == LineChange.Same)).ToList();
			if(starts.Count == 0)
				return false;
			int current = Box.Document.GetLineByOffset(Box.SelectionStart).LineNumber - 1;
			int target = forward ? starts.Where(i => i > current).DefaultIfEmpty(starts[0]).First() : starts.Where(i => i < current).DefaultIfEmpty(starts.Last()).Last();
			Select(Box.Document.GetLineByNumber(target + 1).Offset, 0);
			return true;
		}

		/// <summary>The user has chosen which changes to show, true for the saved ones.</summary>
		public event Action<bool> BaselineChosen;

		/// <summary>Without a committed version there are only unsaved changes.</summary>
		public void ShowBaseline(bool commit, bool hasCommitted)
		{
			CommitButton.IsEnabled = hasCommitted;
			CommitButton.IsChecked = commit && hasCommitted;
			SaveButton.IsChecked = !(commit && hasCommitted);
		}

		private void OnBaselineClick(object sender, RoutedEventArgs e) => BaselineChosen?.Invoke(sender == CommitButton);

		/// <summary>Without changes the current text is shown, whatever changes are chosen.</summary>
		public bool ShowsChanges => ChangesBox.IsChecked == true;
		public event Action ChangesSwitched;

		private void OnChangesClick(object sender, RoutedEventArgs e)
		{
			Refresh();
			ChangesSwitched?.Invoke();
		}

		private void OnPreviousChange(object sender, RoutedEventArgs e) => GoToChange(false);
		private void OnNextChange(object sender, RoutedEventArgs e) => GoToChange(true);

		private void ScrollTo(int start, bool scroll)
		{
			Box.UpdateLayout();
			Marks.MarkLine(start);
			if(!scroll)
				return;
			// A few lines above the found one stay visible
			var view = Box.TextArea.TextView;
			double top = view.GetVisualTopByDocumentLine(Box.Document.GetLineByOffset(start).LineNumber), height = view.DefaultLineHeight;
			if(top < Box.VerticalOffset || top + height > Box.VerticalOffset + Box.ViewportHeight)
				Box.ScrollToVerticalOffset(Math.Max(0, top - 4 * height));
		}

		public void FocusFind()
		{
			FindBox.Focus();
			FindBox.SelectAll();
		}

		/// <summary>Selects the next or the previous match, going round at the end of the text.</summary>
		public bool Find(bool forward, bool fromSelection = false)
		{
			string text = Box.Text, wanted = FindBox.Text;
			int found = -1;
			if(wanted.Length > 0) {
				const StringComparison how = StringComparison.OrdinalIgnoreCase;
				if(forward) {
					int start = Math.Min(text.Length, Box.SelectionStart + (fromSelection || Box.SelectionLength == 0 ? 0 : 1));
					found = text.IndexOf(wanted, start, how);
					if(found < 0)
						found = text.IndexOf(wanted, how);
				} else {
					found = text.Substring(0, Box.SelectionStart).LastIndexOf(wanted, how);
					if(found < 0)
						found = text.LastIndexOf(wanted, how);
				}
			}
			NotFound.Visibility = wanted.Length > 0 && found < 0 ? Visibility.Visible : Visibility.Collapsed;
			if(found >= 0)
				Select(found, wanted.Length);
			return found >= 0;
		}

		private void OnFindChanged(object sender, TextChangedEventArgs e) => Find(true, true);

		private void OnFindKey(object sender, KeyEventArgs e)
		{
			if(e.Key == Key.Enter) {
				Find(Keyboard.Modifiers != ModifierKeys.Shift);
				e.Handled = true;
			} else if(e.Key == Key.Escape) {
				Box.Focus();
				e.Handled = true;
			}
		}

		private void OnCopyAll(object sender, RoutedEventArgs e)
		{
			try {
				Clipboard.SetText(Text);
			} catch(ExternalException) {
				MessageBox.Show(Window.GetWindow(this), "The clipboard is in use by another program, try again.", "GtkSharpSteticDesigner");
			}
		}
	}
}

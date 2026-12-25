using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SteticDesigner.App
{
	/// <summary>Read-only text with a search box.</summary>
	public partial class CodeView : UserControl
	{
		private int marked = -1;

		public CodeView() => InitializeComponent();

		/// <summary>Replaces the text and returns whether it was different. The scroll position stays, so an edit does not move the text away.</summary>
		public bool Show(string text)
		{
			if(Box.Text == text)
				return false;
			double vertical = Box.VerticalOffset, horizontal = Box.HorizontalOffset;
			marked = -1;
			Box.Text = text;
			Box.UpdateLayout();
			Box.ScrollToVerticalOffset(vertical);
			Box.ScrollToHorizontalOffset(horizontal);
			PlaceMark();
			return true;
		}

		/// <summary>Selects a part of the text and scrolls to it.</summary>
		public void Reveal(int start, int length, bool scroll = true)
		{
			Box.Select(start, length);
			// The text of a tab that is just being opened has no lines yet
			if(Box.IsLoaded && Box.ViewportHeight > 0)
				ScrollTo(start, scroll);
			else
				Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => ScrollTo(Box.SelectionStart, scroll)));
		}

		private void ScrollTo(int start, bool scroll)
		{
			Box.UpdateLayout();
			marked = start;
			PlaceMark();
			int line = Box.GetLineIndexFromCharacterIndex(start);
			if(!scroll || line < 0 || Box.LineCount < 1)
				return;
			// A few lines above the found one stay visible
			double height = Box.ExtentHeight / Box.LineCount;
			if(line * height < Box.VerticalOffset || (line + 1) * height > Box.VerticalOffset + Box.ViewportHeight)
				Box.ScrollToVerticalOffset(Math.Max(0, (line - 4) * height));
		}

		/// <summary>Marks the line that was gone to: a text box does not show its selection until it gets the focus.</summary>
		private void PlaceMark()
		{
			var place = marked < 0 || marked > Box.Text.Length || Box.GetLineIndexFromCharacterIndex(marked) < 0 ? Rect.Empty : Box.GetRectFromCharacterIndex(marked);
			Mark.Visibility = place.IsEmpty || double.IsInfinity(place.Y) ? Visibility.Collapsed : Visibility.Visible;
			if(Mark.Visibility != Visibility.Visible)
				return;
			Canvas.SetTop(Mark, place.Y);
			Mark.Height = place.Height;
		}

		private void OnScrolled(object sender, ScrollChangedEventArgs e) => PlaceMark();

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
				Reveal(found, wanted.Length);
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
				Clipboard.SetText(Box.Text);
			} catch(ExternalException) {
				MessageBox.Show(Window.GetWindow(this), "The clipboard is in use by another program, try again.", "Stetic Designer");
			}
		}
	}
}

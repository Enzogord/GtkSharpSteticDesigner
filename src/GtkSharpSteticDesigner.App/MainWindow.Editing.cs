using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public partial class MainWindow
	{
		internal const string TypeFormat = "GtkSharpSteticDesigner.Type";
		private const string ElementFormat = "GtkSharpSteticDesigner.Element";

		#region Commands

		public static readonly RoutedUICommand SaveAllCommand = new RoutedUICommand("Save all", "SaveAll", typeof(MainWindow), new InputGestureCollection { new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Shift) });

		private void CanSave(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CurrentItem?.IsModified == true;
		private void CanSaveAll(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.IsModified == true;
		private void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanUndo == true;
		private void CanRedo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanRedo == true;
		private void CanEdit(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanEditSelected == true && !IsReadingText;
		private void CanCopy(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanCopySelected == true && !IsReadingText;
		private void CanDelete(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanDeleteSelected == true && !IsReadingText;
		// Keys pressed in the text tabs must not change the view
		private void CanPaste(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.Selected != null && !IsReadingText;

		private async void OnSave(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			if(model.CurrentItem is ViewItem view)
				await SaveAsync(view);
		}

		private async void OnSaveAll(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			await SaveAsync();
		}

		/// <summary>Saves one view, or all if none is given.</summary>
		internal async Task<bool> SaveAsync(ViewItem view = null)
		{
			var losses = await model.FindLossesOnSaveAsync(view);
			if(losses.Count > 0 && new CodeUpdateDialog(losses, CodeQuestion.Save) { Owner = this }.ShowDialog() != true)
				return false;
			var renamed = await model.FindRenamedMembersAsync(view);
			if(renamed.Count == 0)
				return await model.SaveAsync(view: view);
			var dialog = new RenameDialog(model, renamed) { Owner = this };
			return ShowRename(dialog) == true && await model.SaveAsync(dialog.Accepted, view);
		}

		private async void OnUndo(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			await model.UndoAsync();
		}

		private async void OnRedo(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			await model.RedoAsync();
		}

		private async void OnDelete(object sender, ExecutedRoutedEventArgs e) => await model.DeleteAsync();
		private async void OnMoveUp(object sender, ExecutedRoutedEventArgs e) => await MoveAsync(-1);
		private async void OnMoveDown(object sender, ExecutedRoutedEventArgs e) => await MoveAsync(1);

		private Task MoveAsync(int delta)
		{
			string id = model.Selected.Id;
			return model.EditAsync(editor => editor.MoveBy(id, delta));
		}

		private async void OnCopy(object sender, ExecutedRoutedEventArgs e) => await CopyAsync();

		private async void OnCut(object sender, ExecutedRoutedEventArgs e)
		{
			if(await CopyAsync())
				await model.DeleteAsync();
		}

		private async Task<bool> CopyAsync()
		{
			string id = model.Selected.Id, markup = null;
			if(!await model.EditAsync(editor => {
				markup = editor.Copy(id);
				return id;
			}))
				return false;
			try {
				Clipboard.SetText(markup);
				return true;
			} catch(COMException) {
				MessageBox.Show(this, "The clipboard is in use by another program, try again.", Title);
				return false;
			}
		}

		private async void OnPaste(object sender, ExecutedRoutedEventArgs e)
		{
			string markup;
			try {
				markup = Clipboard.GetText();
			} catch(COMException) {
				return;
			}
			string target = model.Selected.Id;
			await model.EditAsync(editor => editor.Paste(markup, target));
		}

		private void OnMenuOpened(object sender, RoutedEventArgs e)
		{
			bool inTable = model.SelectedCell != null;
			foreach(var item in ((ContextMenu)sender).Items.OfType<FrameworkElement>().Where(i => i.Tag is string)) {
				var tag = (string)item.Tag;
				if(tag == "bar button")
					((MenuItem)item).Header = !model.IsMenuSelected ? "Add button" : model.Selected.Item == null ? "Add menu" : "Add item after";
				if(PrepareCommand(item, tag))
					continue;
				if(tag.StartsWith("bar"))
					item.Visibility = model.CanAddToBar ? Visibility.Visible : Visibility.Collapsed;
				else
					item.IsEnabled = tag.StartsWith("empty") ? model.IsSelectedInBox : inTable;
			}
		}

		/// <summary>The commands that depend on the class of the element are shown only for it.</summary>
		private bool PrepareCommand(FrameworkElement item, string tag)
		{
			var parts = tag.Split(' ');
			bool isShown, isEnabled = true;
			switch(parts[0]) {
				case "select": {
					var menu = (MenuItem)item;
					menu.Items.Clear();
					foreach(var parent in model.SelectedParents) {
						var choice = new MenuItem { Header = (parent.Caption + "  " + parent.ShortType).Replace("_", "__"), Tag = parent.Id };
						choice.Click += OnSelectParent;
						menu.Items.Add(choice);
					}
					isShown = menu.Items.Count > 0;
					break;
				}
				case "option":
					bool? value = model.SelectedOption(parts[1]);
					isShown = value != null;
					((MenuItem)item).IsChecked = value == true;
					break;
				case "label":
					isShown = model.IsSelected("Gtk.Label");
					break;
				case "check":
					isShown = model.IsSelected("Gtk.CheckButton");
					isEnabled = isShown && (model.Selected.Markup.Value("HasLabel") != "False") != (parts[1] == "True");
					break;
				case "border":
					isShown = model.IsSelected("Gtk.Container") && !model.IsSelected("Gtk.Button");
					break;
				case "page":
					isShown = model.SelectedPage != null;
					isEnabled = isShown && model.PageElement(parts[1] == "previous" ? -1 : parts[1] == "next" ? 1 : 0) != null;
					break;
				case "buttons":
					isShown = model.SelectedButtonBox != null;
					break;
				case "menu" when parts[1] == "submenu":
					isShown = model.IsMenuSelected && model.Selected.Item?.IsSeparator == false;
					break;
				case "menu": {
					var menu = (MenuItem)item;
					menu.Items.Clear();
					foreach(var group in model.SelectedActionGroups.Where(g => g.Actions.Count > 0)) {
						var actions = new MenuItem { Header = (group.Name + (group.IsShared ? " (shared)" : "")).Replace("_", "__") };
						foreach(var action in group.Actions) {
							var choice = new MenuItem { Header = action.Replace("_", "__"), Tag = action };
							choice.Click += OnAddExistingAction;
							actions.Items.Add(choice);
						}
						menu.Items.Add(actions);
					}
					isShown = menu.Items.Count > 0;
					break;
				}
				default:
					return false;
			}
			item.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
			item.IsEnabled = isEnabled;
			return true;
		}

		private async void OnSelectParent(object sender, RoutedEventArgs e)
		{
			e.Handled = true;
			await model.SelectAsync((string)((MenuItem)sender).Tag);
		}

		private static string Argument(object menuItem) => ((string)((MenuItem)menuItem).Tag).Split(' ')[1];

		private async void OnOption(object sender, RoutedEventArgs e)
		{
			string id = model.Selected.Id, name = Argument(sender);
			await model.EditAsync(editor => {
				editor.ToggleOption(id, name);
				return id;
			});
		}

		private async void OnAlign(object sender, RoutedEventArgs e)
		{
			string id = model.Selected.Id, side = Argument(sender);
			await model.EditAsync(editor => {
				editor.AlignText(id, side);
				return id;
			});
		}

		private async void OnHasLabel(object sender, RoutedEventArgs e)
		{
			string id = model.Selected.Id, value = Argument(sender);
			await model.EditAsync(editor => {
				editor.SetProperty(id, "HasLabel", value);
				return id;
			});
		}

		private async void OnBorder(object sender, RoutedEventArgs e)
		{
			string id = model.Selected.Id;
			int delta = int.Parse(Argument(sender));
			await model.EditAsync(editor => {
				editor.ChangeBorderWidth(id, delta);
				return id;
			});
		}

		private async void OnPage(object sender, RoutedEventArgs e) => await ChangePageAsync(Argument(sender));

		internal async System.Threading.Tasks.Task ChangePageAsync(string command)
		{
			var page = model.SelectedPage;
			string element = model.PageElement(command == "previous" ? -1 : command == "next" ? 1 : 0);
			if(page == null || element == null)
				return;
			if(command == "previous" || command == "next") {
				await model.SelectAsync(element);
			} else if(command == "delete") {
				await model.EditAsync(editor => {
					editor.DeletePage(page.Item1, page.Item2);
					return page.Item1;
				});
			} else {
				await model.EditAsync(editor => editor.InsertEmpty(element, command == "after"));
			}
		}

		private async void OnInsertButton(object sender, RoutedEventArgs e)
		{
			if(model.SelectedButtonBox is Tuple<string, string> box)
				await model.EditAsync(editor => editor.InsertButton(box.Item1, box.Item2, true));
		}

		private async void OnAddToBar(object sender, RoutedEventArgs e) => await model.AddToBarAsync((string)((MenuItem)sender).Tag == "bar separator");
		private async void OnAddSubmenu(object sender, RoutedEventArgs e) => await model.AddToBarAsync(false, true);

		private async void OnAddExistingAction(object sender, RoutedEventArgs e)
		{
			e.Handled = true;
			await model.AddToBarAsync(false, false, (string)((MenuItem)sender).Tag);
		}

		private async void OnInsertEmpty(object sender, RoutedEventArgs e)
		{
			string id = model.Selected.Id;
			bool after = (string)((MenuItem)sender).Tag == "empty 1";
			await model.EditAsync(editor => editor.InsertEmpty(id, after));
		}

		private async void OnTableLine(object sender, RoutedEventArgs e)
		{
			var cell = model.SelectedCell;
			if(cell == null)
				return;
			var parts = ((string)((MenuItem)sender).Tag).Split(' ');
			bool column = parts[0] == "column";
			int index = column ? cell.Item3 : cell.Item2;
			await model.EditAsync(editor => {
				if(parts[1] == "delete")
					editor.DeleteLine(cell.Item1, column, index);
				else
					editor.InsertLine(cell.Item1, column, index + int.Parse(parts[1]));
				return null;
			});
		}

		private async void OnKeepMine(object sender, RoutedEventArgs e) => await model.ResolveConflictsAsync(true);
		private async void OnTakeTheirs(object sender, RoutedEventArgs e) => await model.ResolveConflictsAsync(false);

		#endregion

		#region Property fields

		private void OnValueKey(object sender, KeyEventArgs e)
		{
			var field = (FrameworkElement)sender;
			var property = field is ComboBox ? ComboBox.TextProperty : TextBox.TextProperty;
			if(e.Key == Key.Enter && field is TextBox box && Keyboard.Modifiers == ModifierKeys.Shift) {
				box.SelectedText = "\n";
				box.CaretIndex++;
				box.SelectionLength = 0;
				e.Handled = true;
			} else if(e.Key == Key.Enter) {
				field.GetBindingExpression(property)?.UpdateSource();
				e.Handled = true;
			} else if(e.Key == Key.Escape) {
				field.GetBindingExpression(property)?.UpdateTarget();
				e.Handled = true;
			}
		}

		private void OnChooseFlags(object sender, RoutedEventArgs e)
		{
			var button = (Button)sender;
			if(!(button.DataContext is DetailRow row))
				return;
			var menu = FlagsMenu(row);
			menu.PlacementTarget = button;
			menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
			menu.IsOpen = true;
		}

		/// <summary>Checkboxes of the values. The choice is written when the menu is closed, as one change.</summary>
		internal ContextMenu FlagsMenu(DetailRow row)
		{
			var chosen = row.Value.Split(',').Select(v => v.Trim()).ToList();
			var menu = new ContextMenu();
			foreach(var option in row.Options)
				menu.Items.Add(new MenuItem { Header = option.Replace("_", "__"), Tag = option, IsCheckable = true, IsChecked = chosen.Contains(option), StaysOpenOnClick = true });
			menu.Closed += (s, e) => {
				var values = menu.Items.OfType<MenuItem>().Where(i => i.IsChecked).Select(i => (string)i.Tag).ToList();
				if(!values.SequenceEqual(row.Options.Where(chosen.Contains)))
					row.Value = values.Count == 0 ? "0" : string.Join(", ", values);
			};
			return menu;
		}

		private void OnAcceleratorKey(object sender, KeyEventArgs e)
		{
			var key = e.Key == Key.System ? e.SystemKey : e.Key;
			// Tab goes to the next field, Escape leaves the value as it is
			if(Keyboard.Modifiers == ModifierKeys.None && (key == Key.Tab || key == Key.Escape))
				return;
			e.Handled = true;
			if(((FrameworkElement)sender).DataContext is DetailRow row && Accelerator.Name(key, Keyboard.Modifiers) is string name)
				row.Value = name;
		}

		private void OnChoiceClosed(object sender, EventArgs e) => ((ComboBox)sender).GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();

		/// <summary>Replaced in tests.</summary>
		internal Action<string, string> StartEditor = (program, arguments) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = true })?.Dispose();

		private async void OnGoToHandler(object sender, RoutedEventArgs e)
		{
			if(((FrameworkElement)sender).DataContext is DetailRow row)
				await GoToHandlerAsync(row);
		}

		internal async System.Threading.Tasks.Task GoToHandlerAsync(DetailRow row)
		{
			var place = await model.FindHandlerAsync(row);
			if(place != null && place.Path.Length > 0)
				await OpenInEditorAsync(place);
		}

		/// <summary>Replaced in tests.</summary>
		internal Func<string, int, System.Threading.Tasks.Task<bool>> OpenInRunningStudio = VisualStudio.OpenAsync;

		private async System.Threading.Tasks.Task OpenInEditorAsync(HandlerPlace place)
		{
			var command = EditorCommand.For(settings.EditorCommand, place.Path, place.Line);
			if(VisualStudio.IsStudio(command.Item1) && await OpenInRunningStudio(place.Path, place.Line))
				return;
			try {
				StartEditor(command.Item1, command.Item2);
			} catch(Exception ex) when(ex is System.ComponentModel.Win32Exception || ex is System.IO.FileNotFoundException) {
				model.Report("The editor was not started (" + command.Item1 + "): " + ex.Message + ". Choose it in Tools > Code editor.");
			}
		}

		private void OnCloseNotice(object sender, RoutedEventArgs e) => model.ClearNotice();

		private void OnChooseEditor(object sender, RoutedEventArgs e)
		{
			var dialog = new EditorDialog(settings.EditorCommand) { Owner = this };
			if(dialog.ShowDialog() == true)
				ChangeSettings(() => settings.SetEditorCommand(dialog.Command));
		}

		private async void OnReset(object sender, RoutedEventArgs e)
		{
			if(((FrameworkElement)sender).DataContext is DetailRow row)
				await model.CommitAsync(row, "");
		}

		private async void OnChooseIcon(object sender, RoutedEventArgs e)
		{
			if(!(((FrameworkElement)sender).DataContext is DetailRow row) || model.Selected == null)
				return;
			string id = model.Selected.Id;
			// An action refers to a stock icon without a size, the toolbar sets it
			var dialog = new IconDialog(model, row.Value, row.Name == "StockId") { Owner = this };
			// The file may have been reloaded from disk while the dialog was open
			if(dialog.ShowDialog() == true && model.Selected?.Id == id)
				await model.CommitAsync(row, dialog.Value);
		}

		/// <summary>Applies the text of the focused property field. An open menu takes only the keyboard focus from it.</summary>
		private void CommitInput()
		{
			if((Keyboard.FocusedElement as TextBox ?? FocusManager.GetFocusedElement(this) as TextBox) is TextBox box) {
				box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
				if(box.TemplatedParent is ComboBox combo)
					combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
			}
		}

		#endregion

		#region Drag and drop and the control list

		private void OnDragStart(object sender, MouseButtonEventArgs e) => dragStart = e.GetPosition(this);

		private bool IsDragging(MouseEventArgs e)
		{
			var offset = e.GetPosition(this) - dragStart;
			return e.LeftButton == MouseButtonState.Pressed && !(Mouse.Captured is Thumb)
				&& (Math.Abs(offset.X) > SystemParameters.MinimumHorizontalDragDistance * 2 || Math.Abs(offset.Y) > SystemParameters.MinimumVerticalDragDistance * 2);
		}

		private static T DataUnder<T>(object source) where T : class
		{
			for(var element = source as DependencyObject; element != null; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element)) {
				if(element is ScrollBar)
					return null;
				if((element as FrameworkElement)?.DataContext is T found)
					return found;
			}
			return null;
		}

		private void OnPaletteDrag(object sender, MouseEventArgs e)
		{
			if(IsDragging(e) && DataUnder<PaletteItem>(e.OriginalSource) is PaletteItem item)
				DragDrop.DoDragDrop(PaletteList, new DataObject(TypeFormat, item.Type), DragDropEffects.Copy);
		}

		private void OnTreeDrag(object sender, MouseEventArgs e)
		{
			if(IsDragging(e) && DataUnder<ElementNode>(e.OriginalSource) is ElementNode node && node != model.Root && !node.IsEmpty)
				DragDrop.DoDragDrop(Tree, new DataObject(ElementFormat, node.Id), DragDropEffects.Move);
		}

		private void OnPictureDrag(object sender, MouseEventArgs e)
		{
			if(IsDragging(e) && model.CanEditSelected)
				DragDrop.DoDragDrop(Canvas, new DataObject(ElementFormat, model.Selected.Id), DragDropEffects.Move);
		}

		private static DragDropEffects DropEffect(DragEventArgs e) =>
			e.Data.GetDataPresent(TypeFormat) ? DragDropEffects.Copy : e.Data.GetDataPresent(ElementFormat) ? DragDropEffects.Move : DragDropEffects.None;

		private static bool IsBarItem(IDataObject data) => BarItem.IsItem(data.GetData(ElementFormat) as string);

		private void OnPictureDragOver(object sender, DragEventArgs e)
		{
			if(DropEffect(e) == DragDropEffects.None)
				return;
			e.Handled = true;
			var point = e.GetPosition(Canvas);
			var target = model.DropTarget(point.X, point.Y, IsBarItem(e.Data));
			e.Effects = target == null ? DragDropEffects.None : DropEffect(e);
			ShowDropMark(target);
		}

		/// <summary>The frame outlines the container, and the bar at an edge shows on which side of the sibling the element will go.</summary>
		private void ShowDropMark(Tuple<string, Place> target)
		{
			if(target == null) {
				DropMark.Visibility = Visibility.Collapsed;
				return;
			}
			var bounds = model.Picture.Elements.First(i => i.Id == target.Item1);
			DropMark.Margin = new Thickness(bounds.X, bounds.Y, 0, 0);
			DropMark.Width = bounds.Width;
			DropMark.Height = bounds.Height;
			bool horizontal = model.IsInRow(target.Item1);
			DropMark.BorderThickness = target.Item2 == Place.Inside ? new Thickness(2)
				: target.Item2 == Place.Before ? (horizontal ? new Thickness(4, 0, 0, 0) : new Thickness(0, 4, 0, 0))
				: horizontal ? new Thickness(0, 0, 4, 0) : new Thickness(0, 0, 0, 4);
			DropMark.Visibility = Visibility.Visible;
		}

		private void OnDragLeave(object sender, DragEventArgs e) => ShowDropMark(null);

		private async void OnPictureDrop(object sender, DragEventArgs e)
		{
			ShowDropMark(null);
			if(DropEffect(e) == DragDropEffects.None)
				return;
			e.Handled = true;
			var point = e.GetPosition(Canvas);
			if(model.DropTarget(point.X, point.Y, IsBarItem(e.Data)) is Tuple<string, Place> target)
				await DropAsync(e.Data, target.Item1, target.Item2);
		}

		/// <summary>The tree is on another tab than the controls: it opens when something is dragged over its header.</summary>
		private void OnStructureTabDrag(object sender, DragEventArgs e)
		{
			if(DropEffect(e) != DragDropEffects.None)
				StructurePage.IsSelected = true;
		}

		private void OnTreeDragOver(object sender, DragEventArgs e)
		{
			if(DropEffect(e) == DragDropEffects.None)
				return;
			e.Handled = true;
			e.Effects = DataUnder<ElementNode>(e.OriginalSource) == null ? DragDropEffects.None : DropEffect(e);
		}

		private async void OnTreeDrop(object sender, DragEventArgs e)
		{
			if(DropEffect(e) == DragDropEffects.None)
				return;
			e.Handled = true;
			if(DataUnder<ElementNode>(e.OriginalSource) is ElementNode node)
				await DropAsync(e.Data, node.Id, Place.Auto);
		}

		private async Task DropAsync(IDataObject data, string target, Place place)
		{
			string type = data.GetData(TypeFormat) as string, id = data.GetData(ElementFormat) as string;
			// The edit may open a question, so the drag has to end first
			await Dispatcher.Yield(DispatcherPriority.Background);
			if(type != null)
				await model.EditAsync(editor => editor.Add(type, target, place));
			else if(id != null && id != target)
				await model.EditAsync(editor => editor.Move(id, target, place));
		}

		private void OnExpandPalette(object sender, RoutedEventArgs e) => model.ExpandPalette(true);
		private void OnCollapsePalette(object sender, RoutedEventArgs e) => model.ExpandPalette(false);

		private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
		{
			for(var element = e.OriginalSource as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element)) {
				if(element is TreeViewItem item) {
					item.IsSelected = true;
					item.Focus();
					return;
				}
			}
		}

		private async void OnPaletteDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if(DataUnder<PaletteItem>(e.OriginalSource) is PaletteItem item)
				await AddAsync(item);
		}

		private async void OnPaletteKey(object sender, KeyEventArgs e)
		{
			if(e.Key == Key.Enter && PaletteList.SelectedItem is PaletteItem item)
				await AddAsync(item);
		}

		private Task AddAsync(PaletteItem item)
		{
			if(model.Selected == null)
				return Task.CompletedTask;
			string target = model.Selected.Id;
			return model.EditAsync(editor => editor.Add(item.Type, target));
		}

		#endregion

		#region Resizing the view

		private void OnResizeStarted(object sender, DragStartedEventArgs e)
		{
			// Esc must reach the edge, and an unfinished input must not be lost
			CommitInput();
			((Thumb)sender).Focus();
		}

		private Size ResizedBy(object sender, double x, double y) => model.ResizedBy(sender == ResizeBottom ? 0 : x, sender == ResizeRight ? 0 : y);

		private void OnResizeDelta(object sender, DragDeltaEventArgs e)
		{
			// The edge stays in place until the button is released, so the offset is counted from the start
			var size = ResizedBy(sender, e.HorizontalChange, e.VerticalChange);
			ResizeFrame.Width = size.Width;
			ResizeFrame.Height = size.Height;
			ResizeText.Text = size.Width + " x " + size.Height;
			ResizeFrame.Visibility = Visibility.Visible;
		}

		private async void OnResizeCompleted(object sender, DragCompletedEventArgs e)
		{
			bool moved = ResizeFrame.Visibility == Visibility.Visible;
			ResizeFrame.Visibility = Visibility.Collapsed;
			if(moved && !e.Canceled)
				await model.ResizeAsync(new Size(ResizeFrame.Width, ResizeFrame.Height));
		}

		private void OnResizeKey(object sender, KeyEventArgs e)
		{
			if(e.Key != Key.Escape || !((Thumb)sender).IsDragging)
				return;
			((Thumb)sender).CancelDrag();
			e.Handled = true;
		}

		#endregion

		#region Saving

		private async Task<bool> CanLeaveAsync()
		{
			CommitInput();
			if(!model.IsModified)
				return true;
			var answer = MessageBox.Show(this, "Save the changes?\n\n" + string.Join("\n", model.ModifiedViews), "GtkSharpSteticDesigner", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
			return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && await SaveAsync();
		}

		private async void OnClosing(object sender, CancelEventArgs e)
		{
			if(closing || !model.IsModified)
				return;
			e.Cancel = true;
			// A window cannot be closed right inside its closing handler
			await Task.Yield();
			if(await CanLeaveAsync()) {
				closing = true;
				Close();
			}
		}

		#endregion
	}
}

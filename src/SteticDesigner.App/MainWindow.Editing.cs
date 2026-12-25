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
using SteticDesigner.Core;

namespace SteticDesigner.App
{
	public partial class MainWindow
	{
		private const string TypeFormat = "SteticDesigner.Type";
		private const string ElementFormat = "SteticDesigner.Element";

		#region Команды

		private void CanSave(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.IsModified == true;
		private void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanUndo == true;
		private void CanRedo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanRedo == true;
		private void CanEdit(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanEditSelected == true;
		private void CanPaste(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.Selected != null;

		private async void OnSave(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			await model.SaveAsync(AskAboutLosses);
		}

		private async void OnUndo(object sender, ExecutedRoutedEventArgs e) => await model.UndoAsync();
		private async void OnRedo(object sender, ExecutedRoutedEventArgs e) => await model.RedoAsync();
		private async void OnDelete(object sender, ExecutedRoutedEventArgs e) => await model.DeleteAsync();
		private async void OnMoveUp(object sender, ExecutedRoutedEventArgs e) => await MoveAsync(-1);
		private async void OnMoveDown(object sender, ExecutedRoutedEventArgs e) => await MoveAsync(1);

		private Task MoveAsync(int delta)
		{
			string id = model.Selected.Id;
			return model.EditAsync(editor => {
				editor.MoveBy(id, delta);
				return id;
			});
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
				MessageBox.Show(this, "Буфер обмена занят другой программой, попробуйте ещё раз.", Title);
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
			foreach(var item in ((ContextMenu)sender).Items.OfType<MenuItem>().Where(i => i.Tag is string))
				item.IsEnabled = inTable;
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

		#region Поля свойств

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

		private void OnChoiceClosed(object sender, EventArgs e) => ((ComboBox)sender).GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();

		private async void OnReset(object sender, RoutedEventArgs e)
		{
			if(((FrameworkElement)sender).DataContext is DetailRow row)
				await model.CommitAsync(row, "");
		}

		private static void CommitInput()
		{
			if(Keyboard.FocusedElement is TextBox box) {
				box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
				if(box.TemplatedParent is ComboBox combo)
					combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
			}
		}

		#endregion

		#region Перетаскивание и список контролов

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
			if(IsDragging(e) && DataUnder<ElementNode>(e.OriginalSource) is ElementNode node && node != model.Root)
				DragDrop.DoDragDrop(Tree, new DataObject(ElementFormat, node.Id), DragDropEffects.Move);
		}

		private void OnPictureDrag(object sender, MouseEventArgs e)
		{
			if(IsDragging(e) && model.CanEditSelected)
				DragDrop.DoDragDrop(Canvas, new DataObject(ElementFormat, model.Selected.Id), DragDropEffects.Move);
		}

		private static DragDropEffects DropEffect(DragEventArgs e) =>
			e.Data.GetDataPresent(TypeFormat) ? DragDropEffects.Copy : e.Data.GetDataPresent(ElementFormat) ? DragDropEffects.Move : DragDropEffects.None;

		private void OnPictureDragOver(object sender, DragEventArgs e)
		{
			if(DropEffect(e) == DragDropEffects.None)
				return;
			e.Handled = true;
			var point = e.GetPosition(Canvas);
			var target = model.DropTarget(point.X, point.Y);
			e.Effects = target == null ? DragDropEffects.None : DropEffect(e);
			ShowDropMark(target);
		}

		/// <summary>Рамка обводит контейнер, а полоса у края показывает, с какой стороны от соседа встанет элемент.</summary>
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
			if(model.DropTarget(point.X, point.Y) is Tuple<string, Place> target)
				await DropAsync(e.Data, target.Item1, target.Item2);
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

		private Task DropAsync(IDataObject data, string target, Place place) => data.GetData(TypeFormat) is string type
			? model.EditAsync(editor => editor.Add(type, target, place))
			: data.GetData(ElementFormat) is string id && id != target ? model.EditAsync(editor => editor.Move(id, target, place)) : Task.CompletedTask;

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

		#region Сохранение

		private SaveChoice AskAboutLosses(IReadOnlyList<CodeLoss> losses)
		{
			string details = string.Join("\n\n", losses.Select(l => l.View + "\n" + string.Join("\n", l.Lines.Take(8).Select(d => "    " + d.Substring(1)))
				+ (l.Lines.Count > 8 ? "\n    и ещё " + (l.Lines.Count - 8) : "")));
			var answer = MessageBox.Show(this, "В файлах кода есть строки, которых нет в разметке. Если пересоздать код, они пропадут:\n\n" + details
				+ "\n\nДа: пересоздать код\nНет: сохранить только gui.stetic, код этих видов не трогать\nОтмена: ничего не сохранять", "Код правили отдельно от разметки", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
			return answer == MessageBoxResult.Yes ? SaveChoice.Overwrite : answer == MessageBoxResult.No ? SaveChoice.MarkupOnly : SaveChoice.Cancel;
		}

		private async Task<bool> CanLeaveAsync()
		{
			CommitInput();
			if(!model.IsModified)
				return true;
			var answer = MessageBox.Show(this, "Сохранить изменения?\n\n" + string.Join("\n", model.ModifiedViews), "Дизайнер Stetic", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
			return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && await model.SaveAsync(AskAboutLosses);
		}

		private async void OnClosing(object sender, CancelEventArgs e)
		{
			if(closing || !model.IsModified)
				return;
			e.Cancel = true;
			// Закрыть окно прямо из обработчика закрытия нельзя
			await Task.Yield();
			if(await CanLeaveAsync()) {
				closing = true;
				Close();
			}
		}

		#endregion
	}
}

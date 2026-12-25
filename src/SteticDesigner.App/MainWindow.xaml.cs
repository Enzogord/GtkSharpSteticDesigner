using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SteticDesigner.Core;

namespace SteticDesigner.App
{
	public partial class MainWindow : Window
	{
		private Point dragStart;
		private bool closing, treeChanging;
		private readonly DesignerModel model;
		private readonly DispatcherTimer reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
		public static readonly RoutedUICommand OpenControlCommand = new RoutedUICommand("Open the view of the control", "OpenControl", typeof(MainWindow));
		public static readonly RoutedUICommand BackCommand = new RoutedUICommand("Back", "Back", typeof(MainWindow));
		private FileSystemWatcher[] watchers = new FileSystemWatcher[0];
		private bool updating;
		private readonly string[] revealed = new string[3];

		public MainWindow() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "render", "stetic-render.exe")) { }

		public MainWindow(string renderer)
		{
			InitializeComponent();
			model = new DesignerModel(new RenderClient(renderer), (file, solution) => SteticProject.Open(file, solution).Catalog);
			model.PropertyChanged += OnModelChanged;
			DataContext = model;
			reloadTimer.Tick += async (s, e) => {
				reloadTimer.Stop();
				await model.ReloadAsync();
			};
			Closed += (s, e) => {
				foreach(var watcher in watchers)
					watcher.Dispose();
				model.Dispose();
			};
		}

		public Task OpenAsync(string path) => model.OpenAsync(path);

		private void OnModelChanged(object sender, PropertyChangedEventArgs e)
		{
			updating = true;
			try {
				switch(e.PropertyName) {
					case nameof(DesignerModel.SteticFile):
						Watch();
						break;
					case nameof(DesignerModel.IsModified):
						Title = (model.IsModified ? "● " : "") + (model.OpenedFile == null ? "" : model.OpenedFile + " - ") + "Stetic Designer";
						CommandManager.InvalidateRequerySuggested();
						ShowText();
						break;
					case nameof(DesignerModel.UnsavedProjects):
						UnsavedBar.Visibility = model.UnsavedProjects.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
						break;
					case nameof(DesignerModel.CanGoBack):
						BackButton.Visibility = model.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
						break;
					case nameof(DesignerModel.Conflicts):
						ConflictBar.Visibility = model.Conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
						ConflictText.Text = "Changed both here and on disk: " + string.Join(", ", model.Conflicts);
						break;
					case nameof(DesignerModel.Views):
						var views = new ListCollectionView(model.ViewItems.ToList());
						if(model.IsSolution)
							views.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ViewItem.Group)));
						ViewList.ItemsSource = views;
						goto case nameof(DesignerModel.CurrentView);
					case nameof(DesignerModel.CurrentView):
						if(ViewList.SelectedItem != model.CurrentItem || model.CurrentItem == null) {
							ViewList.SelectedItem = model.CurrentItem;
							// A group that has just been expanded has no rows yet
							Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
								if(ViewList.SelectedItem != null)
									ViewList.ScrollIntoView(ViewList.SelectedItem);
							}));
						}
						Hint.Visibility = model.CurrentView == null ? Visibility.Visible : Visibility.Collapsed;
						break;
					case nameof(DesignerModel.Root):
						if(Tree.ItemsSource == null || (Tree.ItemsSource as ElementNode[])?.FirstOrDefault() != model.Root) {
							// Until the new tree is built, TreeView selects the root itself: this is not the user's choice
							treeChanging = true;
							Tree.ItemsSource = model.Root == null ? null : new[] { model.Root };
						}
						break;
					case nameof(DesignerModel.Selected):
						Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SelectInTree));
						ShowText();
						break;
					case nameof(DesignerModel.CodeText):
						ShowText();
						break;
					case nameof(DesignerModel.Picture):
						ShowPicture();
						break;
					case nameof(DesignerModel.SelectionBounds):
						ShowSelection();
						break;
					case nameof(DesignerModel.Details):
						var view = new ListCollectionView(model.Details.ToList());
						view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DetailRow.Group)));
						DetailGrid.ItemsSource = view;
						break;
					case nameof(DesignerModel.Palette):
						var palette = new ListCollectionView(model.Palette.ToList());
						palette.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PaletteItem.Group)));
						PaletteList.ItemsSource = palette;
						break;
					case nameof(DesignerModel.Error):
						ErrorBar.Visibility = string.IsNullOrEmpty(model.Error) ? Visibility.Collapsed : Visibility.Visible;
						break;
				}
			} finally {
				updating = false;
			}
		}

		private void ShowPicture()
		{
			var picture = model.Picture;
			// The picture may have changed while an edge was being dragged
			foreach(var edge in new[] { ResizeRight, ResizeBottom, ResizeCorner }) {
				edge.CancelDrag();
				edge.Visibility = picture == null || picture.Png.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
			}
			if(picture == null || picture.Png.Length == 0) {
				PictureImage.Source = null;
				Canvas.Width = Canvas.Height = 0;
				return;
			}
			var image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(picture.Png);
			image.EndInit();
			PictureImage.Source = image;
			Canvas.Width = picture.Width;
			Canvas.Height = picture.Height;
		}

		private void OnCenterTab(object sender, SelectionChangedEventArgs e)
		{
			if(e.Source == CenterTabs && model != null) {
				Array.Clear(revealed, 0, revealed.Length);
				ShowText();
			}
		}

		/// <summary>Updates the visible text tab and goes to the selected element when another one has been selected.</summary>
		private void ShowText()
		{
			int tab = CenterTabs.SelectedIndex;
			if(tab < 1)
				return;
			bool isCode = tab == 2;
			var view = isCode ? CodeTab : MarkupTab;
			string text = isCode ? model.CodeText : model.MarkupText;
			bool changed = isCode ? view.Show(text, model.SavedCodeText, DesignerModel.CodeLineKey) : view.Show(text, model.SavedMarkupText);
			var part = text.Length == 0 ? null : model.FindSelected(text, isCode);
			string key = model.CurrentView + "/" + model.Selected?.Id;
			if(part == null || revealed[tab] == key && !changed)
				return;
			// After an edit the same element is only marked again, without moving the text
			view.Reveal(part.Item1, part.Item2, revealed[tab] != key);
			revealed[tab] = key;
		}

		private bool IsReadingText => MarkupTab.IsKeyboardFocusWithin || CodeTab.IsKeyboardFocusWithin;

		private void ShowSelection()
		{
			var bounds = model.SelectionBounds;
			Selection.Visibility = bounds == null || model.Selected == model.Root ? Visibility.Collapsed : Visibility.Visible;
			if(bounds == null)
				return;
			Selection.Margin = new Thickness(bounds.Value.X, bounds.Value.Y, 0, 0);
			Selection.Width = bounds.Value.Width;
			Selection.Height = bounds.Value.Height;
			if(model.Selected != model.Root)
				Selection.BringIntoView();
		}

		private void SelectInTree()
		{
			try {
				SelectNode();
			} finally {
				treeChanging = false;
			}
		}

		private void SelectNode()
		{
			if(model.Selected == null || Tree.SelectedItem == model.Selected)
				return;
			ItemsControl container = Tree;
			foreach(var node in PathTo(model.Root, model.Selected)) {
				container.UpdateLayout();
				if(!(container.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem item))
					return;
				if(node == model.Selected) {
					item.IsSelected = true;
					item.BringIntoView();
				} else {
					item.IsExpanded = true;
				}
				container = item;
			}
		}

		private static ElementNode[] PathTo(ElementNode from, ElementNode target)
		{
			if(from == target)
				return new[] { from };
			var rest = from.Children.Select(c => PathTo(c, target)).FirstOrDefault(p => p.Length > 0);
			return rest == null ? new ElementNode[0] : new[] { from }.Concat(rest).ToArray();
		}

		private void Watch()
		{
			foreach(var old in watchers)
				old.Dispose();
			void Changed() => Dispatcher.BeginInvoke(new Action(() => {
				reloadTimer.Stop();
				reloadTimer.Start();
			}));
			watchers = model.SteticFiles.Select(file => {
				var watcher = new FileSystemWatcher(Path.GetDirectoryName(file), Path.GetFileName(file));
				watcher.Changed += (s, e) => Changed();
				watcher.Created += (s, e) => Changed();
				watcher.Renamed += (s, e) => Changed();
				watcher.EnableRaisingEvents = true;
				return watcher;
			}).ToArray();
		}

		private async void OnViewSelected(object sender, SelectionChangedEventArgs e)
		{
			if(!updating && ViewList.SelectedItem is ViewItem view && view != model.CurrentItem)
				await model.ShowAsync(view);
		}

		private async void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
		{
			if(!treeChanging && e.NewValue is ElementNode node)
				await model.SelectAsync(node.Id);
		}

		private async void OnPictureClick(object sender, MouseButtonEventArgs e)
		{
			var point = e.GetPosition(Canvas);
			dragStart = e.GetPosition(this);
			// A click finishes the input in a property field and lets the keys work
			Tree.Focus();
			var id = model.Picture?.ElementAt(point.X, point.Y);
			if(id == null)
				return;
			var selected = model.SelectAsync(id);
			// The first click has already selected the element
			if(e.ClickCount == 2)
				await model.OpenControlAsync();
			await selected;
		}

		private async void OnEmptyClick(object sender, RoutedEventArgs e) => await model.SetShowEmptyAsync(EmptyBox.IsChecked == true);
		private async void OnHiddenClick(object sender, RoutedEventArgs e) => await model.SetShowHiddenAsync(HiddenBox.IsChecked == true);

		private async void OnRefresh(object sender, ExecutedRoutedEventArgs e) => await model.ReloadLibrariesAsync();

		private async void OnOpen(object sender, ExecutedRoutedEventArgs e)
		{
			var dialog = new OpenFileDialog { Title = "Solution or project with Stetic markup", Filter = "Solutions, projects and views|*.sln;gui.stetic;*.csproj;*.cs|Solutions|*.sln|Stetic markup|gui.stetic|C# projects and views|*.csproj;*.cs" };
			if(dialog.ShowDialog(this) == true && (model.IsOpened(dialog.FileName) || await CanLeaveAsync()))
				await model.OpenAsync(dialog.FileName);
		}

		private async void OnDrop(object sender, DragEventArgs e)
		{
			if(e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && (model.IsOpened(files[0]) || await CanLeaveAsync()))
				await model.OpenAsync(files[0]);
		}

		private void CanOpenControl(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanOpenControl == true;
		private void CanGoBack(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanGoBack == true;
		private async void OnOpenControl(object sender, ExecutedRoutedEventArgs e) => await model.OpenControlAsync();
		private async void OnBack(object sender, ExecutedRoutedEventArgs e) => await model.GoBackAsync();

		private async void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if(e.ChangedButton != MouseButton.Left || !model.CanOpenControl || DataUnder<ElementNode>(e.OriginalSource) != model.Selected)
				return;
			e.Handled = true;
			await model.OpenControlAsync();
		}

		private void OnFind(object sender, ExecutedRoutedEventArgs e)
		{
			if(CenterTabs.SelectedIndex > 0 && !LeftTabs.IsKeyboardFocusWithin) {
				(CenterTabs.SelectedIndex == 2 ? CodeTab : MarkupTab).FocusFind();
				return;
			}
			var box = LeftTabs.SelectedIndex == 1 ? PaletteBox : SearchBox;
			box.Focus();
			box.SelectAll();
		}

		private void OnSearchKey(object sender, KeyEventArgs e)
		{
			if((e.Key == Key.Down || e.Key == Key.Enter) && ViewList.Items.Count > 0) {
				ViewList.SelectedIndex = 0;
				ViewList.UpdateLayout();
				(ViewList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
				e.Handled = true;
			}
		}
	}
}

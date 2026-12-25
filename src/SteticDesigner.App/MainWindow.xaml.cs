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
		private readonly DesignerModel model;
		private readonly DispatcherTimer reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
		private FileSystemWatcher watcher;
		private bool updating;

		public MainWindow() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "render", "stetic-render.exe")) { }

		public MainWindow(string renderer)
		{
			InitializeComponent();
			model = new DesignerModel(new RenderClient(renderer), file => SteticProject.Open(file).Catalog);
			model.PropertyChanged += OnModelChanged;
			DataContext = model;
			reloadTimer.Tick += async (s, e) => {
				reloadTimer.Stop();
				await model.ReloadAsync();
			};
			Closed += (s, e) => {
				watcher?.Dispose();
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
						Title = model.SteticFile + " — Дизайнер Stetic";
						Watch();
						break;
					case nameof(DesignerModel.Views):
					case nameof(DesignerModel.CurrentView):
						ViewList.SelectedItem = model.CurrentView;
						if(model.CurrentView != null)
							ViewList.ScrollIntoView(model.CurrentView);
						Hint.Visibility = model.CurrentView == null ? Visibility.Visible : Visibility.Collapsed;
						break;
					case nameof(DesignerModel.Root):
						if(Tree.ItemsSource == null || (Tree.ItemsSource as ElementNode[])?.FirstOrDefault() != model.Root)
							Tree.ItemsSource = model.Root == null ? null : new[] { model.Root };
						break;
					case nameof(DesignerModel.Selected):
						Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SelectInTree));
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
			watcher?.Dispose();
			watcher = new FileSystemWatcher(Path.GetDirectoryName(model.SteticFile), Path.GetFileName(model.SteticFile));
			void Changed() => Dispatcher.BeginInvoke(new Action(() => {
				reloadTimer.Stop();
				reloadTimer.Start();
			}));
			watcher.Changed += (s, e) => Changed();
			watcher.Created += (s, e) => Changed();
			watcher.Renamed += (s, e) => Changed();
			watcher.EnableRaisingEvents = true;
		}

		private async void OnViewSelected(object sender, SelectionChangedEventArgs e)
		{
			if(!updating && ViewList.SelectedItem is string view && view != model.CurrentView)
				await model.ShowAsync(view);
		}

		private async void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
		{
			if(e.NewValue is ElementNode node)
				await model.SelectAsync(node.Id);
		}

		private async void OnPictureClick(object sender, MouseButtonEventArgs e)
		{
			var point = e.GetPosition(Canvas);
			var id = model.Picture?.ElementAt(point.X, point.Y);
			if(id != null)
				await model.SelectAsync(id);
		}

		private async void OnHiddenClick(object sender, RoutedEventArgs e) => await model.SetShowHiddenAsync(HiddenBox.IsChecked == true);

		private async void OnRefresh(object sender, ExecutedRoutedEventArgs e) => await model.ReloadLibrariesAsync();

		private async void OnOpen(object sender, ExecutedRoutedEventArgs e)
		{
			var dialog = new OpenFileDialog { Title = "Проект с разметкой Stetic", Filter = "Разметка Stetic|gui.stetic|Проекты и виды C#|*.csproj;*.cs" };
			if(dialog.ShowDialog(this) == true)
				await model.OpenAsync(dialog.FileName);
		}

		private async void OnDrop(object sender, DragEventArgs e)
		{
			if(e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
				await model.OpenAsync(files[0]);
		}

		private void OnFind(object sender, ExecutedRoutedEventArgs e)
		{
			SearchBox.Focus();
			SearchBox.SelectAll();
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

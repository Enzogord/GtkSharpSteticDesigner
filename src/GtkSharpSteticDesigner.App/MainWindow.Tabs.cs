using System;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The tabs of the open views and the progress of loading.</summary>
	public partial class MainWindow
	{
		public static readonly RoutedUICommand CloseTabCommand = new RoutedUICommand("Close the tab", "CloseTab", typeof(MainWindow));
		private readonly DispatcherTimer loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };

		private void SetUpTabs()
		{
			TabStrip.ItemsSource = model.Tabs;
			((INotifyCollectionChanged)model.Tabs).CollectionChanged += (s, e) => TabStrip.Visibility = model.Tabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			// The end is shown here too, so the bar does not blink between two works
			loadingTimer.Tick += (s, e) => ShowLoading();
			Closed += (s, e) => loadingTimer.Stop();
		}

		private static ViewTab TabOf(object sender) => (ViewTab)((FrameworkElement)sender).DataContext;

		private async void OnTabSelected(object sender, SelectionChangedEventArgs e)
		{
			// A new tab has its place only after the layout
			Dispatcher.BeginInvoke(new Action(() => {
				if(TabStrip.SelectedItem != null)
					TabStrip.ScrollIntoView(TabStrip.SelectedItem);
			}), DispatcherPriority.Background);
			if(updating || model == null)
				return;
			if(!(TabStrip.SelectedItem is ViewTab tab)) {
				// A click with Ctrl takes the selection away, and one tab is always on the screen
				TabStrip.SelectedItem = model.CurrentTab;
				return;
			}
			if(tab == model.CurrentTab)
				return;
			CommitInput();
			await model.ShowAsync(tab);
		}

		private async Task CloseAsync(ViewTab tab)
		{
			if(tab == model.CurrentTab)
				CommitInput();
			await model.CloseTabAsync(tab);
		}

		private async void OnCloseTab(object sender, RoutedEventArgs e) => await CloseAsync(TabOf(sender));

		private async void OnTabMouseDown(object sender, MouseButtonEventArgs e)
		{
			if(e.ChangedButton != MouseButton.Middle)
				return;
			e.Handled = true;
			await CloseAsync(TabOf(sender));
		}

		private async void OnCloseOtherTabs(object sender, RoutedEventArgs e)
		{
			CommitInput();
			await model.CloseTabsAsync(TabOf(sender));
		}

		private async void OnCloseAllTabs(object sender, RoutedEventArgs e)
		{
			CommitInput();
			await model.CloseTabsAsync();
		}

		private void CanCloseTab(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CurrentTab != null;
		private async void OnCloseCurrentTab(object sender, ExecutedRoutedEventArgs e) => await CloseAsync(model.CurrentTab);

		private void OnExpandViews(object sender, RoutedEventArgs e) => model.ExpandProjects(true);
		private void OnCollapseViews(object sender, RoutedEventArgs e) => model.ExpandProjects(false);

		private void ShowLoading()
		{
			var progress = model.Loading;
			loadingTimer.IsEnabled = progress != null;
			LoadingPanel.Visibility = progress == null ? Visibility.Collapsed : Visibility.Visible;
			if(progress == null)
				return;
			LoadingBar.Value = progress.Value;
			LoadingText.Text = progress.Text;
		}

		/// <summary>The panels appear when the opening begins, because the progress is shown in the list of views.</summary>
		private void ShowPanels(bool shown)
		{
			StartPage.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
			Workspace.Visibility = Toolbar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
		}
	}
}

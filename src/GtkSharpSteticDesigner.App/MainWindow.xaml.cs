using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public partial class MainWindow : Window
	{
		private Point dragStart;
		private bool closing, treeChanging;
		private readonly DesignerModel model;
		private readonly DispatcherTimer pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
		public static readonly RoutedUICommand OpenControlCommand = new RoutedUICommand("Open the view of the control", "OpenControl", typeof(MainWindow));
		public static readonly RoutedUICommand BackCommand = new RoutedUICommand("Back", "Back", typeof(MainWindow));
		public static readonly RoutedUICommand LocateCommand = new RoutedUICommand("Show the open view in the list", "Locate", typeof(MainWindow));
		private bool updating;
		private readonly string[] revealed = new string[3];

		private readonly UserSettings settings;

		public MainWindow() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "render", "stetic-render.exe"), new UserSettings(UserSettings.DefaultFile)) { }

		public MainWindow(string renderer, UserSettings settings = null)
		{
			this.settings = settings ?? new UserSettings();
			InitializeComponent();
			Title = ProductVersion.Current.Title;
			SetUpPreview();
			// The menu and the toolbar are always about the view, not about the text of the focused field
			SaveButton.CommandTarget = SaveAllButton.CommandTarget = SaveAllItem.CommandTarget = this;
			// The rows of a project that has just been expanded. While rows are being created, the projects among them report the same
			ViewList.AddHandler(Expander.ExpandedEvent, new RoutedEventHandler((s, e) => {
				if(!rowsMissing)
					CreateRowsLater();
			}));
			// From now on the user decides what is in sight
			ViewList.PreviewMouseWheel += (s, e) => rowInSight = null;
			ViewList.PreviewMouseDown += (s, e) => rowInSight = null;
			UndoItem.CommandTarget = RedoItem.CommandTarget = UndoButton.CommandTarget = RedoButton.CommandTarget = this;
			model = new DesignerModel(new RenderClient(renderer), (file, solution) => SteticProject.Open(file, solution).Catalog);
			model.PropertyChanged += OnModelChanged;
			model.ConfirmReplacing = update => new CodeUpdateDialog(new[] { update }, CodeQuestion.Edit) { Owner = this }.ShowDialog() == true;
			model.ShowAllProperties = this.settings.ShowAllProperties;
			HiddenBox.IsChecked = this.settings.ShowHidden;
			EmptyBox.IsChecked = this.settings.ShowEmpty;
			NamespaceBox.IsChecked = this.settings.ShowNamespaces;
			model.SetCompareWithCommit(this.settings.CompareWithCommit);
			foreach(var tab in new[] { MarkupTab, CodeTab }) {
				tab.ChangesSwitched += ShowText;
				tab.BaselineChosen += commit => {
					ChangeSettings(() => this.settings.SetCompareWithCommit(commit));
					model.SetCompareWithCommit(commit);
				};
			}
			// Nothing is open yet, so nothing is drawn here
			model.SetShowHiddenAsync(this.settings.ShowHidden);
			model.SetShowEmptyAsync(this.settings.ShowEmpty);
			model.AgentMaySave = this.settings.AgentMaySave;
			DataContext = model;
			SetUpTabs();
			ShowRecent();
			pollTimer.Tick += async (s, e) => await model.PollAsync();
			pollTimer.Start();
			Closed += (s, e) => {
				pollTimer.Stop();
				model.Dispose();
			};
		}

		/// <summary>Opens the window as it was closed the last time, and keeps its place when it is closed. Called before the window is shown.</summary>
		internal void RestorePlacement()
		{
			if(settings.WindowBounds is Rect saved) {
				var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
				Width = Math.Min(saved.Width, screens.Width);
				Height = Math.Min(saved.Height, screens.Height);
				if(IsReachable(saved, screens)) {
					WindowStartupLocation = WindowStartupLocation.Manual;
					Left = saved.Left;
					Top = saved.Top;
				}
			}
			var state = WindowState = settings.IsMaximized ? WindowState.Maximized : WindowState.Normal;
			// A minimized window is opened the next time as it was before
			StateChanged += (s, e) => state = WindowState == WindowState.Minimized ? state : WindowState;
			Closing += (s, e) => {
				if(e.Cancel || !IsLoaded)
					return;
				var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
				ChangeSettings(() => settings.SetPlacement((WindowState == WindowState.Minimized ? state : WindowState) == WindowState.Maximized, bounds.IsEmpty ? (Rect?)null : bounds));
			};
		}

		/// <summary>The title can be caught with the mouse. The monitor the window was on may be gone.</summary>
		internal static bool IsReachable(Rect window, Rect screens)
		{
			var title = new Rect(window.Left, window.Top, window.Width, 30);
			title.Intersect(screens);
			return !title.IsEmpty && title.Width >= 100 && title.Height >= 20;
		}

		/// <summary>Asks before a project without views gets its markup.</summary>
		public Func<string, bool> ConfirmNewMarkup { get; set; }

		/// <summary>Offers to start the markup of a GTK# project that has none. False if that has failed.</summary>
		private bool PrepareProject(ref string path)
		{
			if(!(NewMarkup.FindCandidate(path) is string project))
				return true;
			string question = Path.GetFileName(project) + " has no Stetic views yet. Create gtk-gui\\gui.stetic and gtk-gui\\generated.cs and add them to the project?";
			// After a refusal the project is reported as one without views
			if(ConfirmNewMarkup != null ? !ConfirmNewMarkup(question) : MessageBox.Show(this, question, "Start designing", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
				return true;
			try {
				NewMarkup.Create(project);
			} catch(Exception ex) when(ex is EditException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException) {
				model.Report(ex.Message);
				return false;
			}
			path = project;
			return true;
		}

		private const string NoViewText = "Double-click a view on the left";

		public async Task OpenAsync(string path)
		{
			if(!PrepareProject(ref path))
				return;
			if(DesignerModel.FindOpenProblem(path) is string problem) {
				model.Report(problem);
				return;
			}
			if(model.OpenedFile == null)
				Hint.Text = "Opening " + path + "...";
			ShowPanels(true);
			try {
				await model.OpenAsync(path);
			} finally {
				Hint.Text = NoViewText;
				ShowPanels(model.OpenedFile != null);
			}
			if(!model.IsOpened(path))
				return;
			ChangeRecent(() => settings.Remember(model.OpenedFile));
			var marking = MarkViewsAsync();
		}

		private void ShowRecent()
		{
			RecentList.ItemsSource = settings.RecentProjects;
			StartHint.Text = (settings.RecentProjects.Count == 0 ? "Nothing has been opened yet. " : "") + "Choose File > Open (Ctrl+O), or drop a solution or a project here";
		}

		private void ChangeRecent(Action change)
		{
			ChangeSettings(change);
			ShowRecent();
		}

		private void ChangeSettings(Action change)
		{
			try {
				change();
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				model.Report("The settings could not be saved: " + ex.Message);
			}
		}

		private async void OnOpenRecent(object sender, RoutedEventArgs e) => await OpenAsync(((RecentProject)((FrameworkElement)sender).DataContext).Path);
		private void OnForgetRecent(object sender, RoutedEventArgs e) => ChangeRecent(() => settings.Forget(((RecentProject)((FrameworkElement)sender).DataContext).Path));

		/// <summary>The state in git is known at once, and the comparison takes a few seconds for a big solution.</summary>
		private async Task MarkViewsAsync()
		{
			await model.ProcessViewsAsync();
		}

		private void OnModelChanged(object sender, PropertyChangedEventArgs e)
		{
			updating = true;
			try {
				switch(e.PropertyName) {
					case nameof(DesignerModel.SteticFile):
						// The last context menu would keep the views of a closed solution
						if(menuView != null && menuFile != model.OpenedFile) {
							menuView = null;
							menuProject = null;
							menuUpdates = new List<ViewItem>();
						}
						ShowPanels(model.OpenedFile != null);
						// Without a solution the list has no headers of projects
						ExpandViewsButton.IsEnabled = CollapseViewsButton.IsEnabled = model.IsSolution;
						break;
					case nameof(DesignerModel.Loading):
						if(model.Loading != null)
							ShowLoading();
						break;
					case nameof(DesignerModel.ChangedOnDisk):
						ChangedBar.Visibility = model.ChangedOnDisk.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
						ReloadButton.Content = model.IsSolution ? "Reload solution" : "Reload project";
						break;
					case nameof(DesignerModel.Impacts):
						ImpactBar.Visibility = model.Impacts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
						int problems = model.Impacts.Count(i => !i.CanUpdate), updates = model.Impacts.Count - problems;
						ImpactText.Text = "New build of " + model.UpdatedLibraries + ". Affected views: " + model.Impacts.Count + (problems > 0 ? ", " + problems + " of them need your attention" : "");
						UpdateCodeButton.Content = "Update the code (" + updates + ")";
						UpdateCodeButton.IsEnabled = updates > 0;
						break;
					case nameof(DesignerModel.IsModified):
						Title = (model.IsModified ? "● " : "") + (model.OpenedFile == null ? "" : model.OpenedFile + " - ") + ProductVersion.Current.Title;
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
					case nameof(DesignerModel.Filter):
						foreach(var button in FilterPanel.Children.OfType<ToggleButton>())
							button.IsChecked = model.Filter.HasFlag((ViewMarks)button.Tag);
						break;
					case nameof(DesignerModel.Views):
						var views = new ListCollectionView(model.ViewItems.ToList());
						if(model.IsSolution)
							views.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ViewItem.Group)));
						object chosen = ViewList.SelectedItem;
						ViewList.ItemsSource = views;
						if(chosen != null && views.Contains(chosen))
							ViewList.SelectedItem = chosen;
						CreateRowsLater();
						goto case nameof(DesignerModel.CurrentView);
					case nameof(DesignerModel.CurrentView):
						// A view may be selected without being open. The list follows the open view only when another one is opened
						bool isSame = model.CurrentItem == followedView && ViewList.SelectedItem != null;
						followedView = model.CurrentItem;
						if(!isSame && (ViewList.SelectedItem != model.CurrentItem || model.CurrentItem == null)) {
							ViewList.SelectedItem = model.CurrentItem;
							// A group that has just been expanded has no rows yet
							Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
								if(ViewList.SelectedItem != null)
									Reveal(ViewList.SelectedItem);
							}));
						}
						TabStrip.SelectedItem = model.CurrentTab;
						PreviewButton.IsEnabled = PreviewItem.IsEnabled = model.CurrentView != null;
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
					case nameof(DesignerModel.ModifiedViews):
						// Saving another view may have moved this one in the file
						MarkupTab.FirstLine = model.MarkupLine;
						break;
					case nameof(DesignerModel.BaselineMarkupText):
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
					case nameof(DesignerModel.AgentMaySave):
						if(model.AgentMaySave != settings.AgentMaySave)
							ChangeSettings(() => settings.SetAgentMaySave(model.AgentMaySave));
						break;
					case nameof(DesignerModel.AgentStatus):
					case nameof(DesignerModel.AgentViews):
						ShowAgent();
						break;
					case nameof(DesignerModel.AgentQuestion):
						AgentQuestionBar.Visibility = model.AgentQuestion == null ? Visibility.Collapsed : Visibility.Visible;
						AgentQuestionText.Text = model.AgentQuestion == null ? "" : "The agent wants to change " + model.AgentQuestion.Id + ", but its code file differs from the markup and will be written again when it is saved.";
						break;
					case nameof(DesignerModel.Palette):
						var palette = new ListCollectionView(model.Palette.ToList());
						palette.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PaletteItem.Group)));
						PaletteList.ItemsSource = palette;
						break;
					case nameof(DesignerModel.Notice):
						NoticeBar.Visibility = model.Notice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
			Canvas.Width = picture.ImageWidth;
			Canvas.Height = picture.ImageHeight;
			// The edges of the picture are not those of the view while a menu reaches beyond it
			if(picture.ImageWidth != picture.Width || picture.ImageHeight != picture.Height)
				foreach(var edge in new[] { ResizeRight, ResizeBottom, ResizeCorner })
					edge.Visibility = Visibility.Collapsed;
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
			string text = !view.ShowsChanges ? isCode ? model.CodeText : model.MarkupText : isCode ? model.ShownCodeText : model.ShownMarkupText;
			view.FirstLine = isCode ? 1 : model.MarkupLine;
			view.ShowBaseline(model.CompareWithCommit, isCode ? model.HasCommittedCode : model.HasCommittedMarkup);
			bool changed = isCode ? view.Show(text, model.BaselineCodeText, DesignerModel.CodeLineKey) : view.Show(text, model.BaselineMarkupText);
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

		/// <summary>The rows of the tree exist only while its tab is open, so the element is selected in it now.</summary>
		private void OnRightTab(object sender, SelectionChangedEventArgs e)
		{
			if(e.Source != RightTabs || model == null || !StructurePage.IsSelected)
				return;
			treeChanging = true;
			Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SelectInTree));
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

		/// <summary>The open view that the list has already shown.</summary>
		private ViewItem followedView;

		private void OnViewSelected(object sender, SelectionChangedEventArgs e)
		{
			if(ViewList.SelectedItem != null)
				SelectProject(null);
		}

		/// <summary>The project whose header is selected in the list. Rows are not selected at the same time.</summary>
		private PaletteGroup selectedProject;

		private void SelectProject(PaletteGroup group)
		{
			if(group == selectedProject)
				return;
			if(selectedProject != null)
				selectedProject.IsSelected = false;
			selectedProject = group;
			if(group == null)
				return;
			group.IsSelected = true;
			ViewList.UnselectAll();
		}

		private static PaletteGroup ProjectUnder(object source) => DataUnder<ViewItem>(source) == null ? DataUnder<CollectionViewGroup>(source)?.Name as PaletteGroup : null;

		/// <summary>Selects what the context menu is opened for. A view is not opened by this, and several selected views stay selected.</summary>
		private void SelectForMenu(object source)
		{
			if(ProjectUnder(source) is PaletteGroup group)
				SelectProject(group);
			else if(DataUnder<ViewItem>(source) is ViewItem item && !ViewList.SelectedItems.Contains(item)) {
				bool before = updating;
				updating = true;
				ViewList.UnselectAll();
				ViewList.SelectedItem = item;
				updating = before;
			}
		}

		private void OnViewRightClick(object sender, MouseButtonEventArgs e) => SelectForMenu(e.OriginalSource);

		private void OnProjectClick(object sender, MouseButtonEventArgs e)
		{
			// The arrow only opens and closes the project
			for(var element = e.OriginalSource as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element))
				if(element is ToggleButton)
					return;
			if(ProjectUnder(e.OriginalSource) is PaletteGroup group) {
				SelectProject(group);
				ViewList.Focus();
			}
		}

		/// <summary>Selecting does not open a view, only a double click and Enter do.</summary>
		private async void OnViewDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if(e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.None && DataUnder<ViewItem>(e.OriginalSource) is ViewItem item)
				await OpenSelectedAsync(item);
		}

		private async void OnViewKey(object sender, KeyEventArgs e)
		{
			var item = DataUnder<ViewItem>(e.OriginalSource);
			if(e.Key == Key.Enter && item != null) {
				await OpenSelectedAsync(item);
			} else if(e.Key == Key.F2 && item != null) {
				e.Handled = true;
				await AskRenameAsync(item);
			}
		}

		private Task OpenSelectedAsync(ViewItem item) =>
			ViewList.SelectedItems.Count == 1 && ViewList.SelectedItem == item && item != model.CurrentItem ? model.ShowAsync(item) : Task.CompletedTask;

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
			if(StructurePage.IsSelected)
				Tree.Focus();
			else
				PictureScroll.Focus();
			var id = model.Picture?.ElementAt(point.X, point.Y);
			if(id == null)
				return;
			if(BarItem.MenuOfNewItem(id) is string parent) {
				// "New item" of an open menu: like "New button", a double click adds
				if(e.ClickCount == 2)
					await model.AddToMenuAsync(parent);
				else
					await model.SelectAsync(parent);
				return;
			}
			var selected = model.SelectAsync(id);
			// The first click has already selected the element
			if(e.ClickCount == 2 && model.Selected?.IsNewButton == true)
				await model.AddToBarAsync(false);
			else if(e.ClickCount == 2)
				await model.OpenControlAsync();
			await selected;
		}

		private async void OnEmptyClick(object sender, RoutedEventArgs e)
		{
			bool show = EmptyBox.IsChecked == true;
			ChangeSettings(() => settings.SetShowEmpty(show));
			await model.SetShowEmptyAsync(show);
		}

		private const double RowsStep = 1500;
		private object rowInSight;
		private bool rowsMissing;

		/// <summary>
		/// Creates the rows out of sight, some at a time, so that the window does not stop. Without them the list guesses its size from the first project,
		/// and the scroll bars jump while scrolling. Rows are created with the Background priority, that is before the next step.
		/// </summary>
		private void CreateRowsLater()
		{
			VirtualizingPanel.SetCacheLength(ViewList, new VirtualizationCacheLength(RowsStep));
			if(!rowsMissing)
				Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(CreateRows));
			rowsMissing = true;
		}

		private void CreateRows()
		{
			double created = VirtualizingPanel.GetCacheLength(ViewList).CacheAfterViewport;
			var panels = PanelsIn(ViewList).ToList();
			rowsMissing = panels.Count > 0 && created < panels[0].ExtentHeight && created < 200000;
			if(rowsMissing)
				VirtualizingPanel.SetCacheLength(ViewList, new VirtualizationCacheLength(created + RowsStep));
			else
				// The width is taken from the new rows only when the list is measured again
				panels.ForEach(p => p.InvalidateMeasure());
			// The list was scrolled to this row by a guess, and it moves away when the sizes become known
			if(rowInSight != null && rowInSight == ViewList.SelectedItem) {
				ViewList.UpdateLayout();
				ViewList.ScrollIntoView(rowInSight);
			}
			if(rowsMissing)
				Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(CreateRows));
			else
				rowInSight = null;
		}

		private void Reveal(object item)
		{
			ViewList.ScrollIntoView(item);
			rowInSight = rowsMissing ? item : null;
		}

		/// <summary>The panel of the projects and the panels of their views.</summary>
		private static IEnumerable<VirtualizingStackPanel> PanelsIn(DependencyObject part)
		{
			if(part is ListBoxItem)
				return new VirtualizingStackPanel[0];
			var inside = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(part)).SelectMany(i => PanelsIn(VisualTreeHelper.GetChild(part, i)));
			return part is VirtualizingStackPanel panel ? new[] { panel }.Concat(inside) : inside;
		}

		private void OnNamespaceClick(object sender, RoutedEventArgs e) => ChangeSettings(() => settings.SetShowNamespaces(NamespaceBox.IsChecked == true));

		private async void OnHiddenClick(object sender, RoutedEventArgs e)
		{
			bool show = HiddenBox.IsChecked == true;
			ChangeSettings(() => settings.SetShowHidden(show));
			await model.SetShowHiddenAsync(show);
		}

		private void OnAllPropertiesClick(object sender, RoutedEventArgs e) => ChangeSettings(() => settings.SetShowAllProperties(model.ShowAllProperties));

		private void CanRefresh(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.OpenedFile != null;

		private void OnNewView(object sender, ExecutedRoutedEventArgs e) => AskNewView(ViewList.SelectedItem as ViewItem ?? model.CurrentItem, selectedProject);
		private void OnNewViewNear(object sender, RoutedEventArgs e) => AskNewView(menuView ?? model.CurrentItem, menuProject);

		/// <summary>Replaced in tests.</summary>
		internal Action<NewViewDialog> ShowNewView = dialog => dialog.ShowDialog();

		/// <summary>The project, if there is one, goes before the view.</summary>
		private void AskNewView(ViewItem near, PaletteGroup project)
		{
			CommitInput();
			string file = project == null ? null : model.SteticFileOf(project);
			ShowNewView(new NewViewDialog(model, file == null ? near : null, file) { Owner = this });
		}

		private async void OnRenameView(object sender, RoutedEventArgs e) => await AskRenameAsync(menuView);

		/// <summary>Replaced in tests.</summary>
		internal Func<RenameDialog, bool?> ShowRename = dialog => dialog.ShowDialog();
		internal Func<string, bool> Confirm = question => MessageBox.Show(question, "Rename view", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

		internal async Task AskRenameAsync(ViewItem view)
		{
			CommitInput();
			var unsaved = view == null ? new string[0] : model.UnsavedForRename(view);
			if(view == null || unsaved.Count > 0 && (!Confirm("The new name is written to disk, so these views have to be saved first:\n" + string.Join("\n", unsaved) + "\n\nSave all changes now?") || !await SaveAsync() || model.UnsavedForRename(view).Count > 0))
				return;
			// Saving may have read the project again
			var fresh = model.FindItem(view);
			if(fresh != null)
				ShowRename(new RenameDialog(model, fresh) { Owner = this });
		}

		private async void OnDeleteView(object sender, RoutedEventArgs e) => await AskDeleteAsync(menuView);

		/// <summary>Replaced in tests.</summary>
		internal Action<string> Tell = text => MessageBox.Show(text, "Delete view", MessageBoxButton.OK, MessageBoxImage.Information);
		internal Func<string, bool> ConfirmDeletion = question => MessageBox.Show(question, "Delete view", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

		internal async Task AskDeleteAsync(ViewItem view)
		{
			CommitInput();
			var unsaved = view == null ? new string[0] : model.UnsavedForRename(view);
			if(view == null || unsaved.Count > 0 && (!Confirm("The files are changed on disk, so these views have to be saved first:\n" + string.Join("\n", unsaved) + "\n\nSave all changes now?") || !await SaveAsync() || model.UnsavedForRename(view).Count > 0))
				return;
			var fresh = model.FindItem(view);
			if(fresh == null)
				return;
			try {
				ViewDeletion deletion;
				Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
				try {
					deletion = await model.FindDeletionAsync(fresh);
				} finally {
					Mouse.OverrideCursor = null;
				}
				if(deletion.Usages.Count > 0) {
					Tell(fresh.Id + " is used, so it cannot be deleted:\n\n" + string.Join("\n", deletion.Usages.Take(20)) + (deletion.Usages.Count > 20 ? "\nand " + (deletion.Usages.Count - 20) + " more" : ""));
					return;
				}
				var files = deletion.Changes.Files.Where(f => f.IsDeleted).Select(f => f.Path);
				if(ConfirmDeletion("Delete " + fresh.Id + "? Undo cannot bring it back.\n\nThese files are deleted, and the view is taken out of the markup and the projects:\n" + string.Join("\n", files)
					+ (deletion.Changes.Warnings.Count == 0 ? "" : "\n\n" + string.Join("\n", deletion.Changes.Warnings))))
					await model.DeleteViewAsync(fresh, deletion);
			} catch(Exception ex) when(ex is EditException || ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException || ex is AggregateException) {
				Tell("Not deleted: " + ex.Message);
			}
		}

		private async void OnRefresh(object sender, ExecutedRoutedEventArgs e)
		{
			CommitInput();
			await model.ReloadLibrariesAsync();
		}

		private void OnExit(object sender, RoutedEventArgs e)
		{
			CommitInput();
			Close();
		}

		private async void OnOpen(object sender, ExecutedRoutedEventArgs e)
		{
			var dialog = new OpenFileDialog { Title = "Open a solution or a project", Filter = OpenFilter };
			if(dialog.ShowDialog(this) == true)
				await AskAndOpenAsync(dialog.FileName);
		}

		internal const string OpenFilter = "Solutions and projects|*.sln;*.csproj|Solutions|*.sln|Projects|*.csproj";

		/// <summary>Nobody is asked about unsaved changes for a file that is not going to be opened.</summary>
		private async Task AskAndOpenAsync(string path)
		{
			if(DesignerModel.FindOpenProblem(path) != null && NewMarkup.FindCandidate(path) == null || model.IsOpened(path) || await CanLeaveAsync())
				await OpenAsync(path);
		}

		private async void OnDrop(object sender, DragEventArgs e)
		{
			if(e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
				await AskAndOpenAsync(files[0]);
		}

		private void CanOpenControl(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanOpenControl == true;
		private void CanGoBack(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CanGoBack == true;
		private async void OnOpenControl(object sender, ExecutedRoutedEventArgs e) => await model.OpenControlAsync();
		private async void OnBack(object sender, ExecutedRoutedEventArgs e) => await model.GoBackAsync();

		private async void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
		{
			bool isNewButton = model.Selected?.IsNewButton == true;
			if(e.ChangedButton != MouseButton.Left || !model.CanOpenControl && !isNewButton || DataUnder<ElementNode>(e.OriginalSource) != model.Selected)
				return;
			e.Handled = true;
			if(isNewButton)
				await model.AddToBarAsync(false);
			else
				await model.OpenControlAsync();
		}

		/// <summary>A star width squeezes both columns if the grid is filled while it is being laid out.</summary>
		private void OnDetailSize(object sender, SizeChangedEventArgs e)
		{
			if(e.WidthChanged)
				ValueColumn.Width = Math.Max(80, DetailGrid.ActualWidth - DetailGrid.Columns[0].ActualWidth - SystemParameters.VerticalScrollBarWidth - 4);
		}

		private async void OnReloadChanged(object sender, RoutedEventArgs e)
		{
			CommitInput();
			await model.ReloadChangedFilesAsync();
			await MarkViewsAsync();
		}

		private void OnIgnoreChanged(object sender, RoutedEventArgs e) => model.IgnoreChangedFiles();
		private async void OnUpdateCode(object sender, RoutedEventArgs e)
		{
			var updates = await model.PrepareImpactUpdatesAsync();
			if(updates.All(u => u.Losses.Count == 0))
				await model.UpdateImpactsAsync();
			else
				await AskAndUpdateAsync(updates);
		}

		/// <summary>A question is asked only if something is lost.</summary>
		private async void OnUpdateCurrent(object sender, RoutedEventArgs e)
		{
			if(!model.CanUpdateCurrent)
				return;
			var updates = await model.PrepareUpdatesAsync(new[] { model.CurrentItem });
			if(updates.All(u => u.Losses.Count == 0))
				await model.UpdateCodeAsync(updates);
			else
				await AskAndUpdateAsync(updates);
		}

		private async void OnUpdateSelected(object sender, RoutedEventArgs e) => await AskAndUpdateAsync(await model.PrepareUpdatesAsync(menuUpdates));

		private async Task AskAndUpdateAsync(IReadOnlyList<CodeUpdate> updates)
		{
			if(updates.Count == 0)
				return;
			var dialog = new CodeUpdateDialog(updates, CodeQuestion.Update) { Owner = this };
			if(dialog.ShowDialog() == true)
				await model.UpdateCodeAsync(dialog.Chosen);
		}

		private void CanLocate(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = model?.CurrentItem != null;

		private void OnLocate(object sender, ExecutedRoutedEventArgs e)
		{
			model.RevealCurrent();
			// Only this view stays selected
			ViewList.UnselectAll();
			ViewList.SelectedItem = model.CurrentItem;
			// A group that has just been expanded has no rows yet
			Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
				if(model.CurrentItem == null)
					return;
				Reveal(model.CurrentItem);
				ViewList.UpdateLayout();
				(ViewList.ItemContainerGenerator.ContainerFromItem(model.CurrentItem) as ListBoxItem)?.Focus();
			}));
		}

		private void OnFilterClick(object sender, RoutedEventArgs e) =>
			model.Filter = FilterPanel.Children.OfType<ToggleButton>().Where(b => b.IsChecked == true).Aggregate(ViewMarks.None, (sum, b) => sum | (ViewMarks)b.Tag);

		// What the menu was opened for. The selection may change while it is open
		private ViewItem menuView;
		private string menuFile;
		private PaletteGroup menuProject;
		private List<ViewItem> menuUpdates = new List<ViewItem>();

		private void OnViewMenu(object sender, ContextMenuEventArgs e)
		{
			// Several views may be selected: the file is that of the view under the mouse, or of the selected one if the menu is opened with a key
			SelectForMenu(e.OriginalSource);
			menuFile = model.OpenedFile;
			menuProject = selectedProject;
			menuView = menuProject != null ? null : DataUnder<ViewItem>(e.OriginalSource) ?? ViewList.SelectedItem as ViewItem;
			// For a project these are its views in the list
			menuUpdates = (menuProject != null ? ViewList.Items.OfType<ViewItem>().Where(i => i.Group == menuProject) : ViewList.SelectedItems.OfType<ViewItem>()).Where(DesignerModel.CanUpdateCode).ToList();
			OpenLocationItem.IsEnabled = menuView != null && Directory.Exists(Path.GetDirectoryName(menuView.CodeFile));
			OpenLocationItem.ToolTip = menuView?.CodeFile;
			int count = menuUpdates.Count;
			UpdateSelectedItem.Header = count == 0 ? "Update the code" : "Update the code (" + count + ")...";
			UpdateSelectedItem.IsEnabled = count > 0;
			OpenCodeItem.IsEnabled = menuView != null;
			RenameViewItem.IsEnabled = menuView != null;
			DeleteViewItem.IsEnabled = menuView != null;
			CopyNameItem.IsEnabled = CopyFullNameItem.IsEnabled = CopyPathItem.IsEnabled = menuView != null;
			SelectMismatchedItem.IsEnabled = ViewList.Items.OfType<ViewItem>().Any(DesignerModel.CanUpdateCode);
		}

		private void OnAbout(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

		private async void OnOpenCode(object sender, RoutedEventArgs e)
		{
			if(menuView != null && await model.FindClassAsync(menuView) is GtkSharpSteticDesigner.Core.HandlerPlace place)
				await OpenInEditorAsync(place);
		}

		private void OnOpenLocation(object sender, RoutedEventArgs e)
		{
			if(menuView != null)
				StartExplorer(LocationArguments(menuView.CodeFile));
		}

		/// <summary>Replaced in tests.</summary>
		internal Action<string> CopyText = Clipboard.SetText;

		private void Copy(string text)
		{
			try {
				CopyText(text);
			} catch(System.Runtime.InteropServices.ExternalException) {
				MessageBox.Show(this, "The clipboard is in use by another program, try again.", Title);
			}
		}

		private void OnCopyName(object sender, RoutedEventArgs e)
		{
			if(menuView != null)
				Copy(menuView.Name);
		}

		private void OnCopyFullName(object sender, RoutedEventArgs e)
		{
			if(menuView != null)
				Copy(menuView.Id);
		}

		private async void OnCopyPath(object sender, RoutedEventArgs e)
		{
			if(menuView != null && await model.FindClassAsync(menuView) is GtkSharpSteticDesigner.Core.HandlerPlace place)
				Copy(Path.GetFullPath(place.Path));
		}

		/// <summary>Explorer selects the file. If there is no code yet, it shows the folder where the code will be.</summary>
		internal static string LocationArguments(string file) => File.Exists(file) ? "/select,\"" + file + "\"" : "\"" + Path.GetDirectoryName(file) + "\"";

		/// <summary>Replaced in tests.</summary>
		internal Action<string> StartExplorer = arguments => System.Diagnostics.Process.Start("explorer.exe", arguments)?.Dispose();

		/// <summary>Only the views found by the search are selected. The open view stays open.</summary>
		private void OnSelectMismatched(object sender, RoutedEventArgs e)
		{
			updating = true;
			ViewList.UnselectAll();
			foreach(var item in ViewList.Items.OfType<ViewItem>().Where(DesignerModel.CanUpdateCode).ToList())
				ViewList.SelectedItems.Add(item);
			updating = false;
		}
		private void OnDismissImpacts(object sender, RoutedEventArgs e) => model.DismissImpacts();

		private async void OnImpactDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if(DataUnder<ImpactItem>(e.OriginalSource) is ImpactItem item)
				await model.ShowAsync(item);
		}

		private async void OnImpactKey(object sender, KeyEventArgs e)
		{
			if(e.Key == Key.Enter && ImpactList.SelectedItem is ImpactItem item)
				await model.ShowAsync(item);
		}

		private void OnFind(object sender, ExecutedRoutedEventArgs e)
		{
			bool isPalette = ControlsPage.IsSelected && RightTabs.IsKeyboardFocusWithin;
			if(CenterTabs.SelectedIndex > 0 && !ViewsPanel.IsKeyboardFocusWithin && !isPalette) {
				(CenterTabs.SelectedIndex == 2 ? CodeTab : MarkupTab).FocusFind();
				return;
			}
			var box = isPalette ? PaletteBox : SearchBox;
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

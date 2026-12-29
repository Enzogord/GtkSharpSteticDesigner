using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The panels around the picture: their buttons, search boxes and the progress of loading.</summary>
	public partial class SolutionTests
	{
		private static void InWindow(Action<MainWindow, DesignerModel> test, UserSettings settings = null)
		{
			var window = new MainWindow(Paths.Renderer, settings) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				test(window, (DesignerModel)window.DataContext);
			} finally {
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		private static void Pause(int milliseconds = 300) => WindowPicture.Wait(Task.Delay(milliseconds));
		private static void Click(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();

		private static void SavePicture(Window window, string name) => WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, name));

		[Test, RequiresThread(ApartmentState.STA)]
		public void ProjectsAreExpandedAndCollapsedTogether() => InWindow((window, opened) => {
			WindowPicture.Wait(window.OpenAsync(Solution));
			Pause();
			var groups = opened.ViewItems.Select(i => i.Group).Distinct().ToList();
			Assert.That(groups.Count, Is.EqualTo(2));
			Click(window.ExpandViewsButton);
			Pause();
			Assert.That(groups.Select(g => g.IsExpanded), Is.All.True);
			Click(window.CollapseViewsButton);
			Pause();
			Assert.That(groups.Select(g => g.IsExpanded), Is.All.False);
			Assert.That(window.ExpandViewsButton.TranslatePoint(new Point(), window).X, Is.LessThan(window.FilterPanel.TranslatePoint(new Point(), window).X), "before the filters");
			WindowPicture.Wait(window.OpenAsync(Solution));

			// A single project has no headers
			WindowPicture.Wait(window.OpenAsync(Path.GetDirectoryName(Path.GetDirectoryName(AppStetic))));
			Assert.That(window.ExpandViewsButton.IsEnabled, Is.True, "the project is a part of the solution");
		});

		[Test, RequiresThread(ApartmentState.STA)]
		public void SingleProjectHasNothingToCollapse() => InWindow((window, opened) => {
			WindowPicture.Wait(window.OpenAsync(AppProject));
			Assert.That(window.ExpandViewsButton.IsEnabled || window.CollapseViewsButton.IsEnabled, Is.False);
		});

		[Test, RequiresThread(ApartmentState.STA)]
		public void SearchOfControlsHasAHint() => InWindow((window, opened) => {
			WindowPicture.Wait(window.OpenAsync(Solution));
			window.ControlsPage.IsSelected = true;
			Pause();
			bool HasHint() => AllVisuals(window.ControlsPage.Content as DependencyObject).OfType<TextBlock>().Any(t => t.Text == "Search" && t.IsVisible);
			Assert.That(HasHint());
			window.PaletteBox.Text = "entry";
			Pause();
			Assert.That(HasHint(), Is.False);
			window.PaletteBox.Text = "";
			Pause();
			Assert.That(HasHint());
			SavePicture(window, "controls.png");
		});

		/// <summary>The buttons of the panels look like those of the toolbar: no frame until the mouse is over them.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void ButtonsOfAllPanelsHaveTheStyleOfTheToolbar() => InWindow((window, opened) => {
			WindowPicture.Wait(window.OpenAsync(Solution));
			WindowPicture.Wait(opened.ShowAsync("App.Other"));
			foreach(var page in new[] { window.PropertiesPage, window.ControlsPage, window.StructurePage })
				foreach(TabItem center in window.CenterTabs.Items) {
					page.IsSelected = center.IsSelected = true;
					Pause(150);
					var framed = AllVisuals(window.Workspace).OfType<ButtonBase>().Where(b => b.IsVisible && (b is Button || b.GetType() == typeof(ToggleButton) || b is RadioButton) && b.TemplatedParent == null
						&& b.IsChecked() != true && b.BorderThickness != new Thickness(0) && b.BorderBrush?.ToString() != "#00FFFFFF").Select(b => b.Name + " " + b.Content).ToList();
					Assert.That(framed, Is.Empty, page.Header + ", " + center.Header);
				}
			SavePicture(window, "code-buttons.png");
		});

		[Test, RequiresThread(ApartmentState.STA)]
		public void PreviewNeedsAnOpenView() => InWindow((window, opened) => {
			bool[] Offers() => new[] { window.PreviewButton.IsEnabled, window.PreviewItem.IsEnabled, window.PreviewKey.Command.CanExecute(null) };
			Assert.That(Offers(), Is.All.False);
			WindowPicture.Wait(window.OpenAsync(Solution));
			Assert.That(Offers(), Is.All.False);
			WindowPicture.Wait(opened.ShowAsync("App.Other"));
			Assert.That(Offers(), Is.All.True);
			WindowPicture.Wait(opened.CloseTabAsync(opened.Tabs.Single()));
			Assert.That(Offers(), Is.All.False);
		});

		[Test, RequiresThread(ApartmentState.STA)]
		public void ComparisonStartsWithTheLastSaveAndRemembersTheChoice()
		{
			WindowPicture.Wait(CommitGeneratedCodeAsync());
			string file = Path.Combine(temp.Root, @"User\settings.xml");
			InWindow((window, opened) => {
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				window.CenterTabs.SelectedIndex = 1;
				Pause();
				var view = window.MarkupTab;
				Assert.That(view.SaveButton.TranslatePoint(new Point(), view).X, Is.LessThan(view.CommitButton.TranslatePoint(new Point(), view).X), "the last save goes first");
				Assert.That(new[] { opened.HasCommittedMarkup, view.SaveButton.IsChecked, view.CommitButton.IsChecked }, Is.EqualTo(new[] { true, true, false }));
				((ISelectionItemProvider)new RadioButtonAutomationPeer(view.CommitButton)).Select();
				view.CommitButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
				Assert.That(opened.CompareWithCommit);
				Assert.That(new[] { view.SaveButton.Content, view.CommitButton.Content }, Is.EqualTo(new[] { "Unsaved changes", "Saved changes" }));
				WindowPicture.Wait(opened.EditAsync(e => {
					e.SetProperty("label1", "LabelProp", "Edited");
					return null;
				}));
				Pause();
				Assert.That(view.Text, Does.Not.Contain("Edited"), "saved changes are those of the files");
				Assert.That(view.Summary.Text, Is.EqualTo("No changes"));
				void ShowChanges(bool on)
				{
					view.ChangesBox.IsChecked = on;
					view.ChangesBox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
				}
				ShowChanges(false);
				Assert.That(view.Text, Does.Contain("Edited"), "without changes the current text is shown");
				ShowChanges(true);
				Assert.That(view.Text, Does.Not.Contain("Edited"));
			}, new UserSettings(file));
			Assert.That(new UserSettings(file).CompareWithCommit, "the next window starts with the last choice");
		}

		#region Loading

		[Test]
		public async Task LoadingCountsAllViews()
		{
			var seen = new System.Collections.Generic.List<string>();
			double last = 0;
			model.PropertyChanged += (s, e) => {
				if(e.PropertyName != nameof(DesignerModel.Loading) || model.Loading == null)
					return;
				Assert.That(model.Loading.Value, Is.GreaterThanOrEqualTo(last));
				last = model.Loading.Value;
				seen.Add(model.Loading.Text);
			};
			Assert.That(model.Loading, Is.Null);
			await model.OpenAsync(Solution);
			Assert.That(model.Loading, Is.Null);
			Assert.That(seen.First(), Does.StartWith("Opening All.sln"));
			LoadingProgress processing = null;
			model.PropertyChanged += (s, e) => processing = model.Loading ?? processing;
			await model.ProcessViewsAsync();
			Assert.That(processing.Text, Is.EqualTo("Comparing the code: 5 of 5"));
			Assert.That(processing.Value, Is.EqualTo(1).Within(1e-6));
			Assert.That(seen, Has.Some.StartsWith("Processing views: 0 of 5"));
			Assert.That(model.Loading, Is.Null);

			// Everything is known already
			seen.Clear();
			await model.ProcessViewsAsync();
			Assert.That(seen, Is.Empty);
		}

		[Test]
		public async Task FailedOpeningEndsTheProgress()
		{
			File.WriteAllText(AppStetic, "<broken");
			await model.OpenAsync(Solution);
			Assert.That(model.Error, Is.Not.Empty);
			Assert.That(model.Loading, Is.Null);
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void ProgressIsShownBetweenTheSearchAndTheList() => InWindow((window, opened) => {
			Assert.That(window.StartPage.IsVisible);
			double Top(FrameworkElement element) => element.TranslatePoint(new Point(), window).Y;
			bool wasShown = false;
			opened.PropertyChanged += (s, e) => {
				if(e.PropertyName != nameof(DesignerModel.Loading) || opened.Loading == null)
					return;
				window.UpdateLayout();
				Assert.That(window.Workspace.IsVisible && window.LoadingPanel.IsVisible, "also before the solution is opened");
				Assert.That(Top(window.LoadingPanel), Is.GreaterThan(Top(window.SearchBox)).And.LessThan(Top(window.ViewList)));
				if(!wasShown && opened.OpenedFile != null)
					SavePicture(window, "loading.png");
				wasShown |= opened.OpenedFile != null;
			};
			WindowPicture.Wait(window.OpenAsync(Solution));
			for(int i = 0; i < 100 && window.LoadingPanel.IsVisible; i++)
				Pause(100);
			Assert.That(wasShown);
			Assert.That(window.LoadingPanel.IsVisible, Is.False, "hidden after the work");
		});

		[Test, RequiresThread(ApartmentState.STA)]
		public void FailedOpeningReturnsToTheStartPage() => InWindow((window, opened) => {
			File.WriteAllText(AppStetic, "<broken");
			WindowPicture.Wait(window.OpenAsync(Solution));
			Assert.That(opened.Error, Is.Not.Empty);
			Assert.That(window.StartPage.IsVisible && window.RecentPanel.IsVisible && !window.Workspace.IsVisible && !window.Toolbar.IsVisible);
		});

		#endregion

		[Test, RequiresThread(ApartmentState.STA)]
		public void NamesAndThePathOfAViewAreCopiedFromTheMenu()
		{
			string app = Path.Combine(temp.Root, @"App\App.csproj"), file = Path.Combine(temp.Root, @"App\First.cs");
			File.WriteAllText(app, File.ReadAllText(app).Replace("</ItemGroup>", "<Compile Include=\"First.cs\" /></ItemGroup>"));
			File.WriteAllText(file, "namespace App\r\n{\r\n\tpublic partial class First : Gtk.Bin\r\n\t{\r\n\t}\r\n}\r\n");
			InWindow((window, opened) => {
				var copied = new List<string>();
				window.CopyText = copied.Add;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				Pause(800);
				void OpenMenu(UIElement on) => on.RaiseEvent((ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { on, true }, null));
				var items = new[] { window.CopyNameItem, window.CopyFullNameItem, window.CopyPathItem };

				// The view under the mouse, not the open one
				OpenMenu((UIElement)window.ViewList.ItemContainerGenerator.ContainerFromItem(opened.ViewItems.Single(i => i.Id == "App.First")));
				Assert.That(items.Select(i => i.IsEnabled), Is.All.True);
				foreach(var item in items) {
					int before = copied.Count;
					item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
					for(int wait = 0; copied.Count == before && wait < 100; wait++)
						Pause(100);
				}
				Assert.That(copied, Is.EqualTo(new[] { "First", "App.First", file }), "the path is that of the class, not of the generated file");
				Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));

				OpenMenu(AllVisuals(window.ViewList).OfType<TextBlock>().First(t => t.IsVisible && (t.DataContext as System.Windows.Data.CollectionViewGroup)?.Name is PaletteGroup));
				Assert.That(items.Select(i => i.IsEnabled), Is.All.False, "a project is not a view");
			});
		}

		/// <summary>The way of the real mouse: the second press has a count of two.</summary>
		private static void DoubleClick(UIElement on)
		{
			foreach(int count in new[] { 1, 2 }) {
				var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent };
				typeof(MouseButtonEventArgs).GetField("_count", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(press, count);
				on.RaiseEvent(press);
				on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseUpEvent });
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void SelectedViewIsOpenedOnlyWithADoubleClick() => InWindow((window, opened) => {
			WindowPicture.Wait(window.OpenAsync(Solution));
			Pause(800);
			Assert.That(window.Hint.Text, Is.EqualTo("Double-click a view on the left"));
			ViewItem Item(string id) => opened.ViewItems.Single(i => i.Id == id);
			UIElement Row(string id) => (UIElement)window.ViewList.ItemContainerGenerator.ContainerFromItem(Item(id));
			string Selected() => ((ViewItem)window.ViewList.SelectedItem)?.Id;

			window.ViewList.SelectedItem = Item("App.Other");
			Pause(700);
			Assert.That(opened.CurrentView, Is.Null, "selecting opens nothing");
			Assert.That(opened.Tabs, Is.Empty);
			opened.Search = "r";
			Pause();
			Assert.That(Selected(), Is.EqualTo("App.Other"), "the search keeps the selection while nothing is open");
			opened.Search = "";
			Pause();

			DoubleClick(Row("App.Other"));
			Pause(700);
			Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));

			window.ViewList.SelectedItem = Item("App.Third");
			opened.Search = "r";
			Pause(700);
			Assert.That(Selected(), Is.EqualTo("App.Third"), "the search keeps the selection");
			Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));
			opened.Search = "";
			Pause();

			Row("App.Third").RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
			Pause(700);
			Assert.That(opened.CurrentView, Is.EqualTo("App.Third"), "Enter is the double click of the keyboard");
			Assert.That(opened.Tabs.Count, Is.EqualTo(2));
			window.TabStrip.SelectedIndex = 0;
			Pause(700);
			Assert.That(Selected(), Is.EqualTo("App.Other"), "the list follows the tab");
		});
	}

	internal static class ButtonState
	{
		/// <summary>A pressed button has a frame of its own.</summary>
		public static bool? IsChecked(this ButtonBase button) => (button as ToggleButton)?.IsChecked;
	}
}

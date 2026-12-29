using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Several views are open at the same time, each in a tab of its own.</summary>
	public partial class SolutionTests
	{
		private static string TabsOf(DesignerModel opened) => string.Join(" ", opened.Tabs.Select(t => (t.IsCurrent ? "*" : "") + t.Id + (t.IsModified ? "!" : "")));

		private async Task ShowAll(params string[] views)
		{
			foreach(var view in views)
				await model.ShowAsync(view);
		}

		[Test]
		public async Task EveryViewIsOpenedInItsOwnTabOnce()
		{
			await model.OpenAsync(Solution);
			Assert.That(model.Tabs, Is.Empty);
			await ShowAll("App.Other", "Lib.Second", "App.Third", "App.Other");
			Assert.That(TabsOf(model), Is.EqualTo("*App.Other Lib.Second App.Third"));
			Assert.That(model.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Other", "Second", "Third" }));
		}

		[Test]
		public async Task TabRemembersItsSelectionAndUnsavedChanges()
		{
			await model.OpenAsync(Solution);
			await ShowAll("App.Other");
			await model.SelectAsync("label1");
			await model.EditAsync(e => {
				e.SetProperty("label1", "LabelProp", "Changed");
				return null;
			});
			model.Root.IsExpanded = false;
			await ShowAll("App.Third");
			Assert.That(TabsOf(model), Is.EqualTo("App.Other! *App.Third"));
			Assert.That(model.Selected, Is.EqualTo(model.Root));

			var returning = model.ShowAsync(model.Tabs[0]);
			Assert.That(model.Picture?.Png, Is.Not.Null.And.Not.Empty, "the last picture is shown until the new one is drawn");
			await returning;
			Assert.That(model.Selected.Id, Is.EqualTo("label1"));
			Assert.That(model.Root.IsExpanded, Is.False);
			Assert.That(model.MarkupText, Does.Contain(">Changed<"));

			// Closing a tab neither saves nor drops anything
			await model.CloseTabAsync(model.Tabs[0]);
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Other" }));
			await model.ShowAsync("App.Other");
			Assert.That(model.MarkupText, Does.Contain(">Changed<"));
			Assert.That(await model.SaveAsync(), model.Error);
			Assert.That(TabsOf(model), Is.EqualTo("App.Third *App.Other"));
		}

		[Test]
		public async Task OutdatedPictureOfATabIsNotShown()
		{
			await model.OpenAsync(Solution);
			await ShowAll("App.Other", "App.Third");
			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Agent"));
			var returning = model.ShowAsync("App.Other");
			Assert.That(model.Picture, Is.Null);
			await returning;
			Assert.That(model.Picture, Is.Not.Null);
		}

		[Test]
		public async Task ClosedTabGivesPlaceToItsNeighbour()
		{
			await model.OpenAsync(Solution);
			await ShowAll("App.First", "App.Other", "App.Third", "Lib.Second");
			await model.CloseTabAsync(model.Tabs[0]);
			Assert.That(TabsOf(model), Is.EqualTo("App.Other App.Third *Lib.Second"), "another tab stays on the screen");
			await model.CloseTabAsync(model.Tabs[2]);
			Assert.That(TabsOf(model), Is.EqualTo("App.Other *App.Third"), "the last one is followed by the previous one");
			await model.ShowAsync("App.Other");
			await model.CloseTabAsync(model.Tabs[0]);
			Assert.That(TabsOf(model), Is.EqualTo("*App.Third"));
			Assert.That(model.CurrentView, Is.EqualTo("App.Third"));
			await model.CloseTabAsync(model.Tabs[0]);
			Assert.That(model.Tabs, Is.Empty);
			Assert.That(new object[] { model.CurrentView, model.Root, model.Picture, model.IsBusy, model.CodeText, model.MarkupText }, Is.EqualTo(new object[] { null, null, null, false, "", "" }));
			await model.PollAsync();
			await model.SetShowHiddenAsync(true);
			Assert.That(model.Error, Is.Empty);
		}

		[Test]
		public async Task TabClosedWhileItIsDrawnStaysClosed()
		{
			await model.OpenAsync(Solution);
			var showing = model.ShowAsync("App.Other");
			await model.CloseTabAsync(model.Tabs[0]);
			await showing;
			Assert.That(new object[] { model.CurrentView, model.Picture, model.IsBusy, model.CodeText, model.Tabs.Count }, Is.EqualTo(new object[] { null, null, false, "", 0 }));
		}

		[Test]
		public async Task OtherTabsAreClosedTogether()
		{
			await model.OpenAsync(Solution);
			await ShowAll("App.First", "App.Other", "App.Third");
			await model.CloseTabsAsync(model.Tabs[0]);
			Assert.That(TabsOf(model), Is.EqualTo("*App.First"));
			await model.CloseTabsAsync();
			Assert.That(model.Tabs, Is.Empty);
			Assert.That(model.CurrentView, Is.Null);
		}

		[Test]
		public async Task TabsFollowRenamedAndDeletedViews()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			model.AgentMaySave = true;
			await ShowAll("Lib.Panel", "App.Other", "App.Third");
			await Ask("rename_view", "view", "Lib.Panel", "new_name", "Board");
			Assert.That(TabsOf(model), Is.EqualTo("Lib.Board App.Other *App.Third"));
			await Ask("rename_view", "view", "App.Third", "new_name", "Fourth");
			Assert.That(TabsOf(model), Is.EqualTo("Lib.Board App.Other *App.Fourth"));
			await model.ShowAsync("App.Other");
			await Ask("delete_view", "view", "App.Other");
			Assert.That(TabsOf(model), Is.EqualTo("Lib.Board *App.Fourth"), "the neighbour takes the place of a deleted view");
			Assert.That(model.CurrentView, Is.EqualTo("App.Fourth"));
		}

		[Test]
		public async Task AnotherSolutionClosesTheTabs()
		{
			await model.OpenAsync(Solution);
			await ShowAll("App.First", "Lib.Second");
			await model.OpenAsync(AppProject);
			Assert.That(model.Tabs.Count, Is.EqualTo(2), "a project of the solution only shows its views");
			await model.ReloadLibrariesAsync();
			Assert.That(TabsOf(model), Is.EqualTo("App.First *Lib.Second"));
			string copy = Path.Combine(temp.Root, "Copy.sln");
			File.Copy(Solution, copy);
			await model.OpenAsync(copy);
			Assert.That(model.Tabs, Is.Empty);
		}

		[Test]
		public async Task AgentOpensTabsOfChangedViewsInTheBackground()
		{
			WriteCode();
			await model.OpenAsync(Solution);
			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "One"));
			Assert.That(TabsOf(model), Is.EqualTo("*App.Other!"), "nothing else was open");
			Assert.That(model.Picture, Is.Not.Null);

			await EditByAgent("App.Third", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Two"));
			await EditByAgent("App.Third", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Three"));
			Assert.That(TabsOf(model), Is.EqualTo("*App.Other! App.Third!"), "the user goes on with the same view");
			Assert.That(model.Tabs.Select(t => t.IsNew), Is.EqualTo(new[] { false, true }));
			Assert.That(await Ask("get_status"), Does.Contain("Open tabs: App.Other, App.Third"));

			// Neither undo nor saving closes them
			await Ask("undo_task", "view", "App.Third");
			Assert.That(TabsOf(model), Is.EqualTo("*App.Other! App.Third"));
			model.AgentMaySave = true;
			await Ask("save");
			await Ask("get_picture", "view", "Lib.Second");
			Assert.That(TabsOf(model), Is.EqualTo("*App.Other App.Third"), "reading opens nothing");

			await model.ShowAsync("App.Third");
			Assert.That(model.Tabs.Any(t => t.IsNew), Is.False);
			await Ask("create_view", "project", "App", "kind", "widget", "name", "Fresh");
			Assert.That(TabsOf(model), Is.EqualTo("App.Other *App.Third App.Fresh"));
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void TabsAreWrappedChosenAndClosedInTheWindow()
		{
			File.WriteAllText(AppStetic, File.ReadAllText(AppStetic).Replace("</stetic-interface>", string.Concat(Enumerable.Range(10, 20).Select(n => $"  <widget class=\"Gtk.Bin\" id=\"App.LongNameOfAView{n}\" design-size=\"100 100\">\n    <property name=\"MemberName\" />\n  </widget>\n")) + "</stetic-interface>"));
			InWindow((window, opened) => {
				WindowPicture.Wait(window.OpenAsync(Solution));
				Pause();
				Assert.That(window.TabStrip.IsVisible, Is.False, "no tabs yet");
				double[] Rows() => window.TabStrip.Items.Cast<ViewTab>().Select(t => ((FrameworkElement)window.TabStrip.ItemContainerGenerator.ContainerFromItem(t)).TranslatePoint(new Point(), window.TabStrip).Y).Distinct().ToArray();
				ListBoxItem Row(int index) => (ListBoxItem)window.TabStrip.ItemContainerGenerator.ContainerFromIndex(index);
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				WindowPicture.Wait(opened.ShowAsync("App.Third"));
				Pause();
				Assert.That(window.TabStrip.IsVisible);
				Assert.That(Rows().Length, Is.EqualTo(1));
				Assert.That(window.TabStrip.SelectedItem, Is.EqualTo(opened.Tabs[1]));

				window.TabStrip.SelectedIndex = 0;
				Pause(800);
				Assert.That(opened.CurrentView, Is.EqualTo("App.Other"));
				Assert.That(((ViewItem)window.ViewList.SelectedItem).Id, Is.EqualTo("App.Other"), "the list of views follows the tab");

				foreach(int n in Enumerable.Range(10, 20))
					WindowPicture.Wait(opened.ShowAsync("App.LongNameOfAView" + n));
				Pause();
				Assert.That(Rows().Length, Is.GreaterThan(1), "tabs that do not fit go to the next line");
				double bottom = Row(window.TabStrip.SelectedIndex).TranslatePoint(new Point(0, Row(window.TabStrip.SelectedIndex).ActualHeight), window.TabStrip).Y;
				Assert.That(bottom, Is.LessThanOrEqualTo(window.TabStrip.ActualHeight + 1), "the current tab is scrolled into sight");
				SavePicture(window, "tabs.png");

				Click(AllVisuals(Row(0)).OfType<Button>().Single());
				Pause();
				Assert.That(opened.Tabs[0].Id, Is.EqualTo("App.Third"));
				Assert.That(opened.CurrentView, Is.EqualTo("App.LongNameOfAView29"));

				Row(0).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Middle) { RoutedEvent = UIElement.MouseDownEvent });
				Pause();
				Assert.That(opened.Tabs.Count, Is.EqualTo(20));
				MainWindow.CloseTabCommand.Execute(null, window);
				Pause(800);
				Assert.That(opened.CurrentView, Is.EqualTo("App.LongNameOfAView28"));
				Assert.That(window.TabStrip.SelectedItem, Is.EqualTo(opened.Tabs.Last()));

				WindowPicture.Wait(opened.CloseTabsAsync());
				Pause();
				Assert.That(window.TabStrip.IsVisible, Is.False);
				Assert.That(window.Hint.IsVisible);
				Assert.That(window.ViewList.SelectedItem, Is.Null);
			});
		}
	}
}

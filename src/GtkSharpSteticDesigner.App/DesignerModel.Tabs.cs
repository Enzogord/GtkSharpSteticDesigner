using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The open views. One of them is on the screen, and unsaved edits do not depend on the tabs.</summary>
	public sealed partial class DesignerModel
	{
		private readonly ObservableCollection<ViewTab> tabs = new ObservableCollection<ViewTab>();
		/// <summary>What the picture on the screen was drawn from.</summary>
		private string pictureSource;

		public ReadOnlyObservableCollection<ViewTab> Tabs { get; }

		public ViewTab CurrentTab => CurrentView == null ? null : tabs.FirstOrDefault(t => t.Shows(project, CurrentView));

		private ViewTab OpenTab(OpenedProject opened, string view)
		{
			var tab = tabs.FirstOrDefault(t => t.Shows(opened, view));
			if(tab == null)
				tabs.Add(tab = new ViewTab(opened, view));
			return tab;
		}

		public Task ShowAsync(ViewTab tab) => tabs.Contains(tab) ? ShowAsync(tab.Project, tab.Id) : Task.CompletedTask;

		/// <summary>The neighbour takes the place of the closed tab. Unsaved edits of the view stay.</summary>
		public async Task CloseTabAsync(ViewTab tab)
		{
			int index = tabs.IndexOf(tab);
			if(index < 0)
				return;
			bool isCurrent = tab == CurrentTab;
			tabs.RemoveAt(index);
			if(isCurrent)
				await LeaveViewAsync(index);
		}

		/// <summary>Closes all tabs except one.</summary>
		public async Task CloseTabsAsync(ViewTab except = null)
		{
			foreach(var tab in tabs.Where(t => t != except && t != CurrentTab).ToList())
				tabs.Remove(tab);
			if(CurrentTab != except)
				await CloseTabAsync(CurrentTab);
		}

		/// <summary>The view on the screen is closed: shows the tab that is at its place now, if there is one.</summary>
		private async Task LeaveViewAsync(int index)
		{
			version++;
			IsBusy = false;
			CloseView();
			if(tabs.Count > 0)
				await ShowAsync(tabs[Math.Max(0, Math.Min(index, tabs.Count - 1))]);
			else
				Notify();
		}

		/// <summary>Called before another view is shown.</summary>
		private void RememberTab()
		{
			if(!(CurrentTab is ViewTab tab) || Root == null)
				return;
			tab.SelectedId = Selected?.Id;
			tab.Collapsed = new HashSet<string>(Root.All().Where(n => !n.IsExpanded).Select(n => n.Id));
			tab.Picture = Picture;
			tab.PictureSource = pictureSource;
		}

		/// <summary>Brings back the selection of the tab and its picture, if it still shows the same.</summary>
		private void RestoreTab(ViewTab tab)
		{
			foreach(var node in Root.All())
				node.IsExpanded = !tab.Collapsed.Contains(node.Id);
			Selected = Root.All().FirstOrDefault(n => n.Id == tab.SelectedId) ?? Root;
			bool isActual = tab.Picture != null && tab.PictureSource == SourceOf(document.FindView(tab.Id));
			Picture = isActual ? tab.Picture : null;
			pictureSource = isActual ? tab.PictureSource : null;
			tab.IsNew = false;
		}

		private string SourceOf(SteticView view) => showHidden + " " + showEmpty + " " + view.Element.OuterXml;

		/// <summary>Tabs of renamed views get the new names.</summary>
		private void RenameTabs()
		{
			foreach(var tab in tabs)
				if(tab.Project.Document.FindView(tab.Id) == null && renamedViews.FirstOrDefault(r => r.Value == tab.Id && tab.Project.Document.FindView(r.Key) != null).Key is string renamed)
					tab.Rename(renamed);
		}

		private void UpdateTabs()
		{
			foreach(var tab in tabs.ToList()) {
				if(!projects.Contains(tab.Project) || tab.Project.Document.FindView(tab.Id) == null) {
					tabs.Remove(tab);
					continue;
				}
				tab.IsCurrent = tab.Shows(project, CurrentView);
				tab.IsModified = tab.Project.Modified.Contains(tab.Id);
			}
		}

		/// <summary>A view changed by an agent gets a tab, which only the user closes. The user goes on looking at the same view, if there is one.</summary>
		private async Task OpenForAgentAsync(OpenedProject opened, string view)
		{
			if(CurrentView == null)
				await ShowAsync(opened, view);
			else if(OpenTab(opened, view) is ViewTab tab && tab != CurrentTab)
				tab.IsNew = true;
		}
	}
}

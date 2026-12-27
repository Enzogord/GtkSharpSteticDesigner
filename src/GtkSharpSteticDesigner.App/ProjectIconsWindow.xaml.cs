using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public partial class ProjectIconsWindow : Window
	{
		/// <summary>A row of the list.</summary>
		public sealed class Row
		{
			public string Name { get; set; }
			public string Image { get; set; }
			public BitmapSource Picture { get; set; }
		}

		private readonly DesignerModel model;

		public ProjectIconsWindow(DesignerModel model)
		{
			InitializeComponent();
			this.model = model;
			ChoosePicture = () => {
				var dialog = new IconDialog(model, null) { Owner = this };
				return dialog.ShowDialog() == true ? dialog.Value : null;
			};
			Confirm = text => MessageBox.Show(this, text, Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
			Fill(null);
		}

		/// <summary>Returns "resource:..." or "stock:...", null if nothing has been chosen.</summary>
		public Func<string> ChoosePicture { get; set; }
		public Func<string, bool> Confirm { get; set; }

		private void Fill(string select)
		{
			var resources = ProjectResources.Load(model.SteticFile);
			var rows = model.ProjectIconList.Select(icon => {
				var file = resources?.Images.FirstOrDefault(i => i.Value == icon.Image)?.File;
				return new Row { Name = icon.Name, Image = icon.Image, Picture = file == null ? null : IconItem.Decode(() => File.ReadAllBytes(file)) };
			}).ToList();
			List.ItemsSource = rows;
			List.SelectedItem = rows.FirstOrDefault(r => r.Name == select);
		}

		private string Selected => (List.SelectedItem as Row)?.Name;

		private void OnSelected(object sender, SelectionChangedEventArgs e)
		{
			RenameButton.IsEnabled = DeleteButton.IsEnabled = Selected != null;
			if(Selected != null)
				NameBox.Text = Selected;
		}

		private async void OnAdd(object sender, RoutedEventArgs e)
		{
			var image = ChoosePicture();
			if(image != null)
				await AddAsync(NameBox.Text.Trim(), image);
		}

		/// <summary>Without a name of its own the icon is named after the picture.</summary>
		public Task AddAsync(string name, string image)
		{
			if(name.Length == 0 || name == Selected) {
				var picture = image.Substring(image.IndexOf(':') + 1).Split(' ')[0];
				// "resource:App.icons.order.png" is named "order"
				var parts = picture.Split('.');
				name = image.StartsWith("resource:") && parts.Length > 1 ? parts[parts.Length - 2] : picture.Replace("gtk-", "");
			}
			return ChangeAsync(() => ProjectIcons.Add(model.SteticFile, name, image), name, null);
		}

		private async void OnRename(object sender, RoutedEventArgs e) => await RenameAsync(Selected, NameBox.Text.Trim());

		public Task RenameAsync(string name, string newName) => name == newName ? Task.CompletedTask : ChangeAsync(() => ProjectIcons.Rename(model.SteticFile, name, newName), newName, name);

		private async void OnDelete(object sender, RoutedEventArgs e) => await DeleteAsync(Selected);

		public Task DeleteAsync(string name) => ChangeAsync(() => ProjectIcons.Delete(model.SteticFile, name), null, name);

		/// <summary>Writes a change. "old" is the name that stops existing, code written by hand may use it.</summary>
		private async Task ChangeAsync(Func<ChangeSet> find, string select, string old)
		{
			try {
				var users = old == null ? null : model.IconUsers(old);
				if(users?.Count > 0)
					throw new EditException("The icon " + old + " is used in " + string.Join(", ", users.Take(10)) + ". Choose another picture there first");
				var changes = find();
				if(old != null && !Confirm(string.Join("\n\n", new[] { "Code written by hand may use the name \"" + old + "\". It is not searched or changed. Continue?" }.Concat(changes.Warnings))))
					return;
				await model.ChangeIconsAsync(changes);
				Fill(select);
				Show("Written to gui.stetic and " + SteticProject.SharedFile, false);
			} catch(Exception ex) when(ex is EditException || ex is GenerationException || ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is System.Xml.XmlException) {
				Show(ex.Message, true);
			}
		}

		private void Show(string text, bool error)
		{
			Message.Text = text;
			Message.Foreground = error ? Brushes.Firebrick : Brushes.DarkGreen;
		}
	}
}

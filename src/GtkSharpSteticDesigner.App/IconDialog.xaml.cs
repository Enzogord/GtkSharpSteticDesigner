using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using Microsoft.Win32;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>A row of the picture list. The picture is read only when the row becomes visible.</summary>
	public sealed class IconItem
	{
		private readonly Lazy<BitmapSource> picture;

		public IconItem(string name, string value, Func<byte[]> read)
		{
			Name = name;
			Value = value;
			picture = new Lazy<BitmapSource>(() => Decode(read));
		}

		public string Name { get; }
		/// <summary>How the markup refers to the picture.</summary>
		public string Value { get; }
		public ImageSource Picture => picture.Value;
		public string Details => picture.Value == null ? "The picture cannot be shown" : picture.Value.PixelWidth + " x " + picture.Value.PixelHeight;

		/// <summary>Null if this is not a picture.</summary>
		internal static BitmapSource Decode(Func<byte[]> read)
		{
			try {
				var frame = BitmapDecoder.Create(new MemoryStream(read()), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
				frame.Freeze();
				return frame;
			} catch(Exception ex) when(ex is NotSupportedException || ex is FileFormatException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Runtime.InteropServices.COMException) {
				return null;
			}
		}
	}

	/// <summary>Chooses a stock icon or a picture of the project, as the image dialog of MonoDevelop did.</summary>
	public partial class IconDialog : Window
	{
		private readonly DesignerModel model;
		private readonly string current;
		private List<IconItem> images = new List<IconItem>(), stock = new List<IconItem>();
		private bool filling;
		private readonly bool isStockId;

		/// <summary>With isStockId the value is only the name of a stock icon.</summary>
		public IconDialog(DesignerModel model, string current, bool isStockId = false)
		{
			InitializeComponent();
			this.model = model;
			this.isStockId = isStockId;
			this.current = isStockId ? "stock:" + current + " LargeToolbar" : current ?? "";
			if(isStockId)
				ProjectPage.Visibility = SizePanel.Visibility = Visibility.Collapsed;
			filling = true;
			int space = this.current.LastIndexOf(' ');
			SizeBox.SelectedValue = "Menu";
			if(this.current.StartsWith("stock:")) {
				Tabs.SelectedIndex = 1;
				if(space > 0 && SizeBox.Items.OfType<ComboBoxItem>().Any(i => (string)i.Tag == this.current.Substring(space + 1)))
					SizeBox.SelectedValue = this.current.Substring(space + 1);
			}
			filling = false;
		}

		/// <summary>The chosen picture in the notation of the markup, null if nothing is chosen.</summary>
		public string Value => (Tabs.SelectedIndex == 0 ? ProjectList : StockList).SelectedItem is IconItem item ? isStockId ? item.Name : item.Value : null;

		private async void OnLoaded(object sender, RoutedEventArgs e)
		{
			SearchBox.Focus();
			await LoadAsync();
		}

		public async Task LoadAsync()
		{
			if(!isStockId)
				LoadImages(current);
			await LoadStockAsync(current);
		}

		private void LoadImages(string select)
		{
			try {
				var resources = ProjectResources.Load(model.SteticFile);
				AddPanel.IsEnabled = resources != null;
				if(resources == null) {
					Show("There is no csproj file next to the gtk-gui folder", true);
					return;
				}
				images = resources.Images.Select(i => new IconItem(i.Name, i.Value, () => File.ReadAllBytes(i.File))).ToList();
				if(FolderBox.Text.Length == 0) {
					FolderBox.ItemsSource = resources.Images.Select(i => i.Folder).Where(f => f.Length > 0).Distinct().OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
					FolderBox.Text = model.UsualImageFolder(resources);
				}
				Fill(ProjectList, images, select);
			} catch(Exception ex) when(IsExpected(ex)) {
				Show("The project could not be read: " + ex.Message, true);
			}
		}

		private async Task LoadStockAsync(string select)
		{
			string size = (string)SizeBox.SelectedValue;
			try {
				var icons = await model.StockIconsAsync(size);
				// Another size may have been chosen while the icons were being drawn
				if(size != (string)SizeBox.SelectedValue)
					return;
				stock = icons.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => new IconItem(i.Key, "stock:" + i.Key + " " + size, () => i.Value)).ToList();
				Fill(StockList, stock, select);
			} catch(EditException ex) {
				Show(ex.Message, true);
			}
		}

		private void Fill(ListBox list, List<IconItem> items, string select)
		{
			var parts = SearchBox.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			list.ItemsSource = items.Where(i => parts.All(p => i.Name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
			list.SelectedItem = items.FirstOrDefault(i => i.Value == select);
			if(list.SelectedItem != null)
				list.ScrollIntoView(list.SelectedItem);
			OkButton.IsEnabled = Value != null;
		}

		private static string Selected(ListBox list) => (list.SelectedItem as IconItem)?.Value;

		private void OnSearch(object sender, TextChangedEventArgs e)
		{
			Fill(ProjectList, images, Selected(ProjectList));
			Fill(StockList, stock, Selected(StockList));
		}

		private async void OnSizeChanged(object sender, SelectionChangedEventArgs e)
		{
			if(filling || !IsLoaded)
				return;
			var name = (StockList.SelectedItem as IconItem)?.Name;
			await LoadStockAsync("stock:" + name + " " + SizeBox.SelectedValue);
		}

		private void OnAdd(object sender, RoutedEventArgs e)
		{
			var dialog = new OpenFileDialog { Title = "Add a picture to the project", Filter = ProjectResources.Filter };
			if(dialog.ShowDialog(this) == true)
				AddImage(dialog.FileName);
		}

		/// <summary>Embeds a picture into the project and selects it.</summary>
		public bool AddImage(string file)
		{
			try {
				if(IconItem.Decode(() => File.ReadAllBytes(file)) == null)
					throw new EditException("This is not a picture: " + file);
				var resources = ProjectResources.Load(model.SteticFile) ?? throw new EditException("There is no csproj file next to the gtk-gui folder");
				var added = resources.Add(file, FolderBox.Text.Trim());
				SearchBox.Text = "";
				Tabs.SelectedIndex = 0;
				LoadImages(added.Value);
				Show(added.Name + " is in " + Path.GetFileName(resources.ProjectFile) + ". Build the project before running it", false);
				return true;
			} catch(Exception ex) when(IsExpected(ex) || ex is EditException) {
				Show(ex.Message, true);
				return false;
			}
		}

		private static bool IsExpected(Exception ex) => ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is ArgumentException || ex is NotSupportedException;

		private void Show(string text, bool error)
		{
			Message.Text = text;
			Message.Foreground = error ? Brushes.Firebrick : Brushes.DarkGreen;
		}

		private void OnSelected(object sender, SelectionChangedEventArgs e)
		{
			if(OkButton != null && ProjectList != null && StockList != null)
				OkButton.IsEnabled = Value != null;
		}

		private void OnDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if((e.OriginalSource as FrameworkElement)?.DataContext is IconItem && Value != null)
				DialogResult = true;
		}

		private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
	}
}

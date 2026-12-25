using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SteticDesigner.App
{
	/// <summary>Shows what will change in the code files before they are written.</summary>
	public partial class CodeUpdateDialog : Window
	{
		public sealed class Row : INotifyPropertyChanged
		{
			private bool isChosen;

			public event PropertyChangedEventHandler PropertyChanged;

			public CodeUpdate Update { get; internal set; }
			public bool CanChoose { get; internal set; }
			public string Id => Update.Id;
			public string Count => "differences: " + Update.Differences.Count;
			public string Losses => string.Join("\n", Update.Losses);
			public bool HasLosses => Update.Losses.Count > 0;

			public bool IsChosen
			{
				get => isChosen;
				set {
					isChosen = value;
					PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChosen)));
				}
			}
		}

		private readonly bool isSaving;

		/// <summary>When saving, the views cannot be chosen: all of them are saved or none.</summary>
		public CodeUpdateDialog(IReadOnlyList<CodeUpdate> updates, bool isSaving)
		{
			InitializeComponent();
			this.isSaving = isSaving;
			Rows = updates.OrderByDescending(u => u.Losses.Count > 0).Select(u => new Row { Update = u, CanChoose = !isSaving, IsChosen = isSaving || u.Losses.Count == 0 }).ToList();
			foreach(var row in Rows)
				row.PropertyChanged += (s, e) => ShowCount();
			int losing = Rows.Count(r => r.HasLosses);
			if(isSaving)
				Title = "Save";
			Intro.Text = isSaving ? "The code files of these views have event handlers or elements that are not in the markup, and not because of your changes. Saving removes them from the code. To keep them, cancel and add them to the markup first."
				: "The code files will be written again from the markup. The markup does not change."
				+ (losing > 0 ? " Views that lose event handlers or elements are shown first and are not selected (" + losing + "): add the missing things to the markup first if the program needs them." : "");
			AllButton.Visibility = SafeButton.Visibility = isSaving || Rows.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
			List.ItemsSource = Rows;
			List.SelectedIndex = 0;
			ShowCount();
		}

		public IReadOnlyList<Row> Rows { get; }
		public IReadOnlyList<CodeUpdate> Chosen => Rows.Where(r => r.IsChosen).Select(r => r.Update).ToList();

		private void ShowCount()
		{
			OkButton.Content = isSaving ? "Save anyway" : "Update the code (" + Rows.Count(r => r.IsChosen) + ")";
			OkButton.IsEnabled = Rows.Any(r => r.IsChosen);
		}

		private void OnSelected(object sender, SelectionChangedEventArgs e) => Details.Text = string.Join("\n", (List.SelectedItem as Row)?.Update.Differences ?? new string[0]);

		private void OnListKey(object sender, KeyEventArgs e)
		{
			if(e.Key != Key.Space || !(List.SelectedItem is Row row) || !row.CanChoose)
				return;
			row.IsChosen = !row.IsChosen;
			e.Handled = true;
		}

		private void OnAll(object sender, RoutedEventArgs e)
		{
			foreach(var row in Rows)
				row.IsChosen = true;
		}

		private void OnSafe(object sender, RoutedEventArgs e)
		{
			foreach(var row in Rows)
				row.IsChosen = !row.HasLosses;
		}

		private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
	}
}

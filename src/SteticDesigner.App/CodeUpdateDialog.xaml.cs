using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SteticDesigner.Core;

namespace SteticDesigner.App
{
	/// <summary>What the user is asked about: writing the code, saving the edits or starting to edit a view with outdated code.</summary>
	public enum CodeQuestion { Update, Save, Edit }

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

		private readonly CodeQuestion question;

		/// <summary>The views can be chosen only for an update: when saving, all of them are saved or none.</summary>
		public CodeUpdateDialog(IReadOnlyList<CodeUpdate> updates, CodeQuestion question)
		{
			InitializeComponent();
			this.question = question;
			bool isUpdate = question == CodeQuestion.Update;
			Rows = updates.OrderByDescending(u => u.Losses.Count > 0).Select(u => new Row { Update = u, CanChoose = isUpdate, IsChosen = !isUpdate || u.Losses.Count == 0 }).ToList();
			foreach(var row in Rows)
				row.PropertyChanged += (s, e) => ShowCount();
			int losing = Rows.Count(r => r.HasLosses);
			if(!isUpdate)
				Title = question == CodeQuestion.Save ? "Save" : "The code differs from the markup";
			Intro.Text = question == CodeQuestion.Edit ? "The code file of this view already differs from the markup. If you change the view, saving writes the whole file again from the markup, and what is only in the code now is lost. To keep it, cancel and move it to the markup first."
				: question == CodeQuestion.Save ? "The code files of these views have event handlers or elements that are not in the markup, and not because of your changes. Saving removes them from the code. To keep them, cancel and add them to the markup first."
				: "The code files will be written again from the markup. The markup does not change."
				+ (losing > 0 ? " Views that lose event handlers or elements are shown first and are not selected (" + losing + "): add the missing things to the markup first if the program needs them." : "");
			AllButton.Visibility = SafeButton.Visibility = !isUpdate || Rows.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
			if(Rows.Count == 1) {
				// The differences get the space
				ListRow.MinHeight = 0;
				ListRow.MaxHeight = 200;
				ListRow.Height = GridLength.Auto;
			}
			Details.Loaded += (s, e) => Marks.InvalidateVisual();
			List.ItemsSource = Rows;
			List.SelectedIndex = 0;
			ShowCount();
		}

		public IReadOnlyList<Row> Rows { get; }
		public IReadOnlyList<CodeUpdate> Chosen => Rows.Where(r => r.IsChosen).Select(r => r.Update).ToList();

		private void ShowCount()
		{
			OkButton.Content = question == CodeQuestion.Save ? "Save anyway" : question == CodeQuestion.Edit ? "Change the view" : "Update the code (" + Rows.Count(r => r.IsChosen) + ")";
			OkButton.IsEnabled = Rows.Any(r => r.IsChosen);
		}

		private void OnSelected(object sender, SelectionChangedEventArgs e)
		{
			var update = (List.SelectedItem as Row)?.Update;
			var lines = update?.Lines ?? new string[0];
			Description.Text = update?.Description ?? "";
			// The sign is drawn next to the line, the same way as on the Code tab
			Details.Text = string.Join("\n", lines.Select(d => d.Substring(1)));
			Details.ScrollToHome();
			Marks.Show(Details, lines.Select(l => l[0] == '+' ? LineChange.Added : l[0] == '-' ? LineChange.Removed : LineChange.Same).ToList());
		}

		private void OnDetailsScrolled(object sender, ScrollChangedEventArgs e) => Marks.InvalidateVisual();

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

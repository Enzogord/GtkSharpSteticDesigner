using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace GtkSharpSteticDesigner.App
{
	public partial class EditorDialog : Window
	{
		public EditorDialog(string command)
		{
			InitializeComponent();
			var known = EditorCommand.Known();
			KnownBox.ItemsSource = known;
			KnownBox.SelectedItem = known.Cast<KeyValuePair<string, string>?>().FirstOrDefault(k => k.Value.Value == command);
			CommandBox.Text = command;
		}

		public string Command => CommandBox.Text.Trim();

		private void OnKnownChanged(object sender, SelectionChangedEventArgs e)
		{
			if(KnownBox.SelectedItem is KeyValuePair<string, string> item)
				CommandBox.Text = item.Value;
		}

		private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
	}
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public partial class MainWindow
	{
		/// <summary>F9 shows the usual data, the menu and the button offer the other sets.</summary>
		private void SetUpPreview()
		{
			foreach(var set in PreviewSets.All) {
				var item = new MenuItem { Header = "With " + set, Tag = set };
				if(set == PreviewSets.Everything)
					item.Header = "With everything visible and enabled";
				item.Click += OnPreview;
				PreviewItem.Items.Add(item);
			}
			PreviewKey = new KeyBinding(new PreviewCommand(this), Key.F9, ModifierKeys.None);
			InputBindings.Add(PreviewKey);
		}

		internal KeyBinding PreviewKey { get; private set; }

		private void OnPreviewMenu(object sender, RoutedEventArgs e)
		{
			var menu = new ContextMenu { PlacementTarget = PreviewButton, Placement = PlacementMode.Bottom };
			foreach(MenuItem source in PreviewItem.Items) {
				var item = new MenuItem { Header = source.Header, Tag = source.Tag };
				item.Click += OnPreview;
				menu.Items.Add(item);
			}
			menu.IsOpen = true;
		}

		private async void OnPreview(object sender, RoutedEventArgs e) => await model.PreviewAsync((string)((MenuItem)sender).Tag);

		private sealed class PreviewCommand : ICommand
		{
			private readonly MainWindow window;

			public PreviewCommand(MainWindow window) => this.window = window;

			public event System.EventHandler CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
			public bool CanExecute(object parameter) => window.model.CurrentView != null;
			public async void Execute(object parameter) => await window.model.PreviewAsync(PreviewSets.Usual);
		}
	}
}

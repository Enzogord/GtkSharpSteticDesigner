using System.Windows;

namespace SteticDesigner.App
{
	public partial class App : Application
	{
		protected override async void OnStartup(StartupEventArgs e)
		{
			base.OnStartup(e);
			var window = new MainWindow();
			window.Show();
			// A solution can be followed by a file whose view must be shown
			foreach(var path in e.Args)
				await window.OpenAsync(path);
		}
	}
}

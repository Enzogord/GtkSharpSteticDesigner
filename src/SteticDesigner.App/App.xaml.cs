using System.Linq;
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
			if(e.Args.Length > 0)
				await window.OpenAsync(e.Args.First());
		}
	}
}

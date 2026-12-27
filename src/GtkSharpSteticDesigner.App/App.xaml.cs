using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace GtkSharpSteticDesigner.App
{
	public partial class App : Application
	{
		private readonly List<DateTime> errors = new List<DateTime>();

		public static string LogFile => Path.Combine(Path.GetTempPath(), "GtkSharpSteticDesigner-errors.log");

		/// <summary>An unexpected error must not take unsaved changes with it. If errors keep repeating, the program is closed as usual.</summary>
		private void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
		{
			try {
				File.AppendAllText(LogFile, DateTime.Now.ToString("s") + " " + e.Exception + Environment.NewLine + Environment.NewLine);
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				// The message is still shown
			}
			errors.Add(DateTime.UtcNow);
			if(!(MainWindow?.DataContext is DesignerModel model) || errors.Count(t => t > DateTime.UtcNow.AddSeconds(-10)) > 5)
				return;
			e.Handled = true;
			model.Report("Unexpected error: " + e.Exception.Message + " Save your changes and restart the designer. Details: " + LogFile);
		}

		protected override async void OnStartup(StartupEventArgs e)
		{
			base.OnStartup(e);
			DispatcherUnhandledException += OnUnexpectedError;
			var window = new MainWindow();
			window.RestorePlacement();
			window.Show();
			window.AcceptAgents(AgentPipe.NameOf(System.Diagnostics.Process.GetCurrentProcess().Id));
			// Connected agents get the server of this version. A failure is shown when the user connects an agent
			var installing = Task.Run(() => {
				try {
					new AgentServer().Install();
				} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) { }
			});
			// A solution can be followed by a file whose view must be shown
			foreach(var path in e.Args)
				await window.OpenAsync(path);
		}
	}
}

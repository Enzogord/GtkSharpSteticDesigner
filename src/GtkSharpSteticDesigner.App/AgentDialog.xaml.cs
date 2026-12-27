using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Connects the designer to Claude Code, and shows the settings for other agents.</summary>
	public partial class AgentDialog : Window
	{
		private readonly AgentServer server;

		public AgentDialog(AgentServer server, DesignerModel model)
		{
			this.server = server;
			DataContext = model;
			InitializeComponent();
			ShowSettings();
		}

		private async void OnLoaded(object sender, RoutedEventArgs e) => await RefreshAsync(async () => {
			try {
				await Task.Run(() => server.Install());
				return null;
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				return "The server could not be copied: " + ex.Message;
			}
		});

		private async void OnConnect(object sender, RoutedEventArgs e) => await RefreshAsync(server.ConnectAsync);
		private async void OnDisconnect(object sender, RoutedEventArgs e) => await RefreshAsync(server.DisconnectAsync);

		/// <summary>Does the work and shows the state after it. The work returns its problem or null.</summary>
		internal async Task RefreshAsync(Func<Task<string>> work)
		{
			ConnectButton.IsEnabled = DisconnectButton.IsEnabled = false;
			StatusText.Text = "Asking Claude Code...";
			string problem = await work();
			var state = await server.FindStateAsync();
			ProblemText.Text = problem ?? "";
			ProblemText.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
			StatusText.Text = Describe(state);
			ConnectButton.Content = state.Connection == AgentConnection.OtherFile ? "Update" : "Connect";
			ConnectButton.IsEnabled = state.Connection == AgentConnection.None || state.Connection == AgentConnection.OtherFile;
			DisconnectButton.IsEnabled = state.Connection == AgentConnection.Connected || state.Connection == AgentConnection.OtherFile;
		}

		private static string Describe(AgentServer.State state)
		{
			switch(state.Connection) {
				case AgentConnection.NoClaude: return "Claude Code was not found on this computer.";
				case AgentConnection.None: return "Not connected.";
				case AgentConnection.Connected: return "Connected. Start a new chat to use it: the chats that are already open do not see the designer.";
				case AgentConnection.OtherFile: return "Connected with another file:\n" + state.Details + "\nUpdate the connection so that it does not depend on that place.";
				case AgentConnection.OtherScope: return "Connected in the settings of a project or a folder, not for all projects:\n" + state.Details;
				default: return "The state is not known. Claude Code reports: " + state.Details;
			}
		}

		private void ShowSettings()
		{
			SettingsBox.Text = FormatBox.SelectedIndex == 1 ? server.TomlSettings : server.JsonSettings;
			CopyButton.Content = "Copy";
		}

		private void OnFormat(object sender, SelectionChangedEventArgs e)
		{
			// The first choice is made while the window is being created
			if(SettingsBox != null)
				ShowSettings();
		}

		private void OnCopy(object sender, RoutedEventArgs e)
		{
			try {
				Clipboard.SetText(SettingsBox.Text);
				CopyButton.Content = "Copied";
			} catch(COMException) {
				// Another program holds the clipboard. The text can still be selected
				CopyButton.Content = "Not copied";
			}
		}
	}
}

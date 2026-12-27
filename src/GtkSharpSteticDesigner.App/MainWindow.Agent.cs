using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The connection of an agent to the window.</summary>
	public partial class MainWindow
	{
		private AgentPipe agentPipe;

		/// <summary>Lets agents of the same user connect to this window.</summary>
		internal void AcceptAgents(string pipe)
		{
			var tools = new AgentTools(model) { IsUserAsked = () => ComponentDispatcher.IsThreadModal };
			try {
				agentPipe = new AgentPipe(pipe, (connection, name, tool, arguments) => Dispatcher.InvokeAsync(() => {
					model.SetAgent(connection, name);
					return tools.CallAsync(tool, arguments);
				}).Task.Unwrap(), connection => Dispatcher.InvokeAsync(() => model.SetAgent(connection, null)));
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				model.Report("Agents cannot connect to this window: " + ex.Message);
				return;
			}
			Closed += (s, e) => agentPipe.Dispose();
		}

		private void OnProjectIcons(object sender, RoutedEventArgs e)
		{
			if(model.SteticFile != null)
				new ProjectIconsWindow(model) { Owner = this }.ShowDialog();
		}

		private void OnConnectAgent(object sender, RoutedEventArgs e) => new AgentDialog(new AgentServer(), model) { Owner = this }.ShowDialog();

		private void ShowAgent()
		{
			AgentBar.Visibility = model.AgentStatus.Length > 0 || model.AgentViews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			AgentText.Text = model.AgentStatus.Length > 0 ? model.AgentStatus : "The agent has disconnected";
			AgentViewsText.Visibility = model.AgentViews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			AgentList.ItemsSource = model.AgentViews;
		}

		private async void OnAgentView(object sender, RoutedEventArgs e) => await model.ShowAsync((ViewItem)((FrameworkElement)sender).DataContext);

		private void OnReviewAgent(object sender, RoutedEventArgs e)
		{
			if(model.AgentQuestion is AgentQuestion question && model.ConfirmReplacing(question.Update) && question == model.AgentQuestion)
				model.AnswerAgent(true);
		}

		private void OnRefuseAgent(object sender, RoutedEventArgs e) => model.AnswerAgent(false);
	}
}

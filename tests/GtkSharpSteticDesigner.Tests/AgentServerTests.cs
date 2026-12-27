using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;
using GtkSharpSteticDesigner.Mcp;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The settings of the user are never touched: a script plays the part of Claude Code.</summary>
	public class AgentServerTests
	{
		private TempProject temp;
		private AgentServer server;

		private string Folder => Path.Combine(temp.Root, "my place", "mcp");
		private string Registered => Path.Combine(temp.Root, AgentServer.Name + ".txt");
		private string Former => Path.Combine(temp.Root, "stetic-designer.txt");
		private static string Source => Path.GetDirectoryName(typeof(McpServer).Assembly.Location);

		[SetUp]
		public void SetUp()
		{
			temp = new TempProject();
			string script = Path.Combine(temp.Root, "claude.cmd");
			File.WriteAllText(script, "@echo off\r\nset N=%5\r\nif %2==get set N=%3\r\nset F=" + temp.Root + "\\%N%.txt\r\nif %2==get goto get\r\nif %2==add goto add\r\n"
				+ "if not exist \"%F%\" goto none\r\ndel \"%F%\"\r\nexit /b 0\r\n"
				+ ":get\r\nif not exist \"%F%\" goto none\r\necho gtksharp-stetic-designer:\r\necho   Scope: %SCOPE% config\r\necho   Type: stdio\r\nset /p C=<\"%F%\"\r\necho   Command: %C%\r\nexit /b 0\r\n"
				+ ":add\r\nif defined REFUSE goto refuse\r\n>\"%F%\" echo %~7\r\nexit /b 0\r\n"
				+ ":refuse\r\necho no space 1>&2\r\nexit /b 1\r\n"
				+ ":none\r\necho No MCP server named \"gtksharp-stetic-designer\". 1>&2\r\nexit /b 1\r\n", Encoding.Default);
			server = New();
		}

		private AgentServer New(string scope = "User", bool refuses = false) =>
			new AgentServer(Source, Folder, Path.Combine(temp.Root, "claude.cmd"), new Dictionary<string, string> { ["SCOPE"] = scope, ["REFUSE"] = refuses ? "1" : "" });

		[TearDown]
		public void TearDown() => temp.Dispose();

		private static async Task<AgentConnection> State(AgentServer server) => (await server.FindStateAsync()).Connection;

		[Test]
		public async Task ServerIsConnectedAndDisconnected()
		{
			Assert.That(await State(server), Is.EqualTo(AgentConnection.None));
			Assert.That(await server.ConnectAsync(), Is.Null);
			Assert.That(File.ReadAllText(Registered).Trim(), Is.EqualTo(Path.Combine(Folder, "stetic-mcp.exe")));
			Assert.That(File.Exists(server.File));
			Assert.That(await State(server), Is.EqualTo(AgentConnection.Connected));
			Assert.That(await server.ConnectAsync(), Is.Null, "connecting again changes nothing");
			Assert.That(await server.DisconnectAsync(), Is.Null);
			Assert.That(await State(server), Is.EqualTo(AgentConnection.None));
			Assert.That(await server.DisconnectAsync(), Does.Contain("No MCP server"));
		}

		[Test]
		public async Task ConnectionWithAnotherFileIsUpdated()
		{
			File.WriteAllText(Registered, @"E:\old place\stetic-mcp.exe" + "\r\n");
			var state = await server.FindStateAsync();
			Assert.That(state.Connection, Is.EqualTo(AgentConnection.OtherFile));
			Assert.That(state.Details, Is.EqualTo(@"E:\old place\stetic-mcp.exe"));
			Assert.That(await State(New("Project")), Is.EqualTo(AgentConnection.OtherScope));
			Assert.That(await server.ConnectAsync(), Is.Null);
			Assert.That(await State(server), Is.EqualTo(AgentConnection.Connected));
		}

		[Test]
		public async Task ConnectionUnderTheFormerNameIsRemoved()
		{
			File.WriteAllText(Former, @"E:\old place\stetic-mcp.exe" + "\r\n");
			Assert.That(await State(server), Is.EqualTo(AgentConnection.None));
			Assert.That(await server.ConnectAsync(), Is.Null);
			Assert.That(File.Exists(Former), Is.False);
			Assert.That(await State(server), Is.EqualTo(AgentConnection.Connected));

			File.WriteAllText(Former, @"E:\somebody\other.exe" + "\r\n");
			Assert.That(await server.ConnectAsync(), Is.Null);
			Assert.That(File.Exists(Former), "a server of somebody else with that name stays");
		}

		[Test]
		public async Task ProblemsAreReported()
		{
			Assert.That(await New(refuses: true).ConnectAsync(), Does.Contain("no space"));
			Assert.That(await State(new AgentServer(Source, Folder, Path.Combine(temp.Root, "missing.exe"))), Is.EqualTo(AgentConnection.Unknown));
			File.WriteAllText(Path.Combine(temp.Root, "file"), "");
			Assert.That(await new AgentServer(Source, Path.Combine(temp.Root, "file"), server.Claude).ConnectAsync(), Does.Contain("could not be copied"));
			Assert.That(AgentServer.FindClaude(new[] { "", "\"" + temp.Root + "\"" }), Is.EqualTo(server.Claude));
			Assert.That(AgentServer.FindClaude(new[] { Folder }), Is.Null);
		}

		/// <summary>An agent keeps its server running for days.</summary>
		[Test]
		public void RunningServerIsReplacedAndWorksOn()
		{
			server.Install();
			using(var running = Process.Start(new ProcessStartInfo(server.File, "--pipe none") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })) {
				string Ping()
				{
					running.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}");
					return running.StandardOutput.ReadLine();
				}
				Assert.That(Ping(), Does.Contain("result"));
				string newer = Directory.CreateDirectory(Path.Combine(temp.Root, "newer")).FullName;
				File.WriteAllText(Path.Combine(newer, "stetic-mcp.exe"), "new version");
				File.WriteAllText(Path.Combine(newer, "stetic-mcp.exe.config"), "");
				var update = new AgentServer(newer, Folder, server.Claude);
				update.Install();
				update.Install();
				Assert.That(File.ReadAllText(server.File), Is.EqualTo("new version"));
				Assert.That(Ping(), Does.Contain("result"));
				Assert.That(Directory.GetFiles(Folder, "*.old").Length, Is.EqualTo(1));
				running.StandardInput.Close();
				Assert.That(running.WaitForExit(10000));
				update.Install();
				Assert.That(Directory.GetFiles(Folder).Select(Path.GetFileName), Is.EquivalentTo(new[] { "stetic-mcp.exe", "stetic-mcp.exe.config" }));
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void DialogShowsTheStateAndTheSettings()
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
			File.WriteAllText(Registered, @"E:\old place\stetic-mcp.exe" + "\r\n");
			var model = new DesignerModel(new RenderClient(Paths.Renderer), (file, solution) => SteticProject.Open(file, solution).Catalog);
			var dialog = new AgentDialog(server, model) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
			dialog.Show();
			try {
				void Until(Func<bool> ready)
				{
					for(int i = 0; i < 100 && !ready(); i++)
						WindowPicture.Wait(Task.Delay(100));
				}
				void Click(System.Windows.Controls.Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				Until(() => dialog.ConnectButton.IsEnabled);
				Assert.That(dialog.StatusText.Text, Does.Contain("old place"));
				Assert.That(dialog.ConnectButton.Content, Is.EqualTo("Update"));
				WindowPicture.Save(dialog, Path.Combine(TestContext.CurrentContext.WorkDirectory, "agent-dialog.png"));
				Assert.That(dialog.SaveBox.IsChecked, Is.False);
				Assert.That(dialog.SaveBox.Content, Is.EqualTo(DesignerModel.PermissionText));
				dialog.SaveBox.IsChecked = true;
				Assert.That(model.AgentMaySave);
				Click(dialog.ConnectButton);
				Until(() => dialog.DisconnectButton.IsEnabled);
				Assert.That(dialog.StatusText.Text, Does.StartWith("Connected. Start a new chat"));
				Assert.That(dialog.ConnectButton.IsEnabled || dialog.ProblemText.IsVisible, Is.False);
				Click(dialog.DisconnectButton);
				Until(() => dialog.ConnectButton.IsEnabled);
				Assert.That(dialog.StatusText.Text, Is.EqualTo("Not connected."));

				var json = (IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(dialog.SettingsBox.Text);
				Assert.That(((IDictionary<string, object>)((IDictionary<string, object>)json["mcpServers"])["gtksharp-stetic-designer"])["command"], Is.EqualTo(server.File));
				dialog.FormatBox.SelectedIndex = 1;
				Assert.That(dialog.SettingsBox.Text, Does.StartWith("[mcp_servers.gtksharp-stetic-designer]\ncommand = \"").And.Contain("my place\\\\mcp"));
			} finally {
				dialog.Close();
				model.Dispose();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}
	}
}

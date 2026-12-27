using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GtkSharpSteticDesigner.Mcp
{
	/// <summary>The open windows of the designer. A connection is kept, so that the window shows that an agent works with it.</summary>
	public sealed class Windows : IDisposable
	{
		private const string Program = "GtkSharpSteticDesigner";
		/// <summary>Loading the libraries of a big solution takes a while.</summary>
		private const int Timeout = 180000;
		private readonly string[] pipes;
		private readonly Dictionary<string, Connection> connections = new Dictionary<string, Connection>();
		private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };

		private sealed class Connection : IDisposable
		{
			public NamedPipeClientStream Stream;
			public StreamReader Reader;
			public StreamWriter Writer;

			public void Dispose() => Stream.Dispose();
		}

		/// <summary>The names of the pipes, or null to look for running designers.</summary>
		public Windows(string[] pipes) => this.pipes = pipes;

		/// <summary>The id of a window is the number of its process, and the pipe is named after it.</summary>
		private IReadOnlyList<string> Find()
		{
			if(pipes != null)
				return pipes;
			int session;
			using(var own = Process.GetCurrentProcess())
				session = own.SessionId;
			var result = new List<string>();
			foreach(var process in Process.GetProcessesByName(Program))
				using(process)
					if(process.SessionId == session)
						result.Add(process.Id.ToString());
			return result;
		}

		private string PipeOf(string window) => pipes != null ? window : Program + "-" + window;

		public ToolResult Call(string agent, string tool, IDictionary<string, object> arguments)
		{
			var windows = Find();
			foreach(var closed in connections.Keys.Except(windows).ToList())
				Forget(closed);
			if(windows.Count == 0)
				return Error("GtkSharpSteticDesigner is not running. Ask the user to start it and to open the solution");
			if(tool == "list_windows")
				return new ToolResult { Text = Describe(agent, windows) };
			var passed = new Dictionary<string, object>(arguments);
			string window = passed.TryGetValue("window", out var chosen) ? Convert.ToString(chosen) : null;
			passed.Remove("window");
			if(string.IsNullOrEmpty(window)) {
				if(windows.Count > 1)
					return Error("Several designer windows are open, pass the id of one of them as window:\n" + Describe(agent, windows));
				window = windows[0];
			}
			return windows.Contains(window) ? Send(window, agent, tool, passed) : Error("There is no window " + window + ". Open windows:\n" + Describe(agent, windows));
		}

		private string Describe(string agent, IReadOnlyList<string> windows) =>
			string.Join("\n", windows.Select(w => w + ": " + Send(w, agent, "get_status", new Dictionary<string, object>()).Text.Split('\n')[0].Trim()));

		private static ToolResult Error(string text) => new ToolResult { IsError = true, Text = text };

		private ToolResult Send(string window, string agent, string tool, IDictionary<string, object> arguments)
		{
			try {
				if(!connections.TryGetValue(window, out var connection))
					connections[window] = connection = Connect(PipeOf(window));
				connection.Writer.WriteLine(json.Serialize(new Dictionary<string, object> { ["agent"] = agent, ["tool"] = tool, ["arguments"] = arguments }));
				var reading = connection.Reader.ReadLineAsync();
				if(!reading.Wait(Timeout)) {
					Forget(window);
					return Error("The designer has not answered in " + Timeout / 60000 + " minutes. An edit may still be made: check with get_markup before repeating it");
				}
				if(reading.Result == null)
					throw new IOException("the window is closed");
				var answer = (IDictionary<string, object>)json.DeserializeObject(reading.Result);
				return new ToolResult { Text = (string)answer["text"], IsError = (bool)answer["error"], Png = (string)answer["png"] };
			} catch(Exception ex) when(ex is IOException || ex is TimeoutException || ex is UnauthorizedAccessException || ex is ObjectDisposedException || ex is AggregateException) {
				Forget(window);
				return Error("No connection to the designer window: " + ex.GetBaseException().Message + ". If the window is open, it may be an older version, then the user has to restart it");
			}
		}

		private static Connection Connect(string pipe)
		{
			var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
			try {
				stream.Connect(3000);
			} catch {
				stream.Dispose();
				throw;
			}
			return new Connection { Stream = stream, Reader = new StreamReader(stream, new UTF8Encoding(false)), Writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true } };
		}

		private void Forget(string window)
		{
			if(connections.TryGetValue(window, out var connection))
				connection.Dispose();
			connections.Remove(window);
		}

		public void Dispose()
		{
			foreach(var connection in connections.Values)
				connection.Dispose();
			connections.Clear();
		}
	}
}

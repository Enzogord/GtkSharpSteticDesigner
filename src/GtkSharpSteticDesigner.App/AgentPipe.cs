using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>
	/// The local pipe through which stetic-mcp passes the calls of an agent to this window. Only programs of the same user on the same computer can open it.
	/// A message is one line of JSON: the name of the agent, the tool and its arguments, and in return the text, the picture and the error flag.
	/// </summary>
	internal sealed class AgentPipe : IDisposable
	{
		private readonly string name;
		private readonly Func<object, string, string, IDictionary<string, object>, Task<AgentAnswer>> call;
		private readonly Action<object> disconnected;
		private readonly HashSet<NamedPipeServerStream> streams = new HashSet<NamedPipeServerStream>();
		private bool disposed;

		public static string NameOf(int process) => "GtkSharpSteticDesigner-" + process;

		public AgentPipe(string name, Func<object, string, string, IDictionary<string, object>, Task<AgentAnswer>> call, Action<object> disconnected)
		{
			this.name = name;
			this.call = call;
			this.disconnected = disconnected;
			// The first one is created at once, so that a problem is known to the caller
			var first = Create();
			Task.Run(() => AcceptAsync(first));
		}

		private NamedPipeServerStream Create()
		{
			var security = new PipeSecurity();
			security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
			security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
			var stream = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
			lock(streams) {
				if(disposed)
					stream.Dispose();
				else
					streams.Add(stream);
			}
			return stream;
		}

		private async Task AcceptAsync(NamedPipeServerStream stream)
		{
			try {
				while(true) {
					await stream.WaitForConnectionAsync();
					var connected = stream;
					var serving = Task.Run(() => ServeAsync(connected));
					stream = Create();
				}
			} catch(Exception ex) when(IsClosed(ex)) {
				// The window is closed
			}
		}

		private async Task ServeAsync(NamedPipeServerStream stream)
		{
			try {
				var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
				var reader = new StreamReader(stream, new UTF8Encoding(false));
				var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
				string line;
				while((line = await reader.ReadLineAsync()) != null) {
					var message = json.DeserializeObject(line) as IDictionary<string, object> ?? new Dictionary<string, object>();
					object Value(string key) => message.TryGetValue(key, out var value) ? value : null;
					var answer = await call(stream, Value("agent") as string ?? "unknown", Value("tool") as string ?? "", Value("arguments") as IDictionary<string, object>);
					await writer.WriteLineAsync(json.Serialize(new Dictionary<string, object> { ["text"] = answer.Text, ["error"] = answer.IsError, ["png"] = answer.Png == null ? null : Convert.ToBase64String(answer.Png) }));
				}
			} catch(Exception ex) when(IsClosed(ex) || ex is ArgumentException) {
				// The agent has gone or sends something else
			} finally {
				lock(streams)
					streams.Remove(stream);
				stream.Dispose();
				if(!disposed)
					disconnected(stream);
			}
		}

		private static bool IsClosed(Exception ex) => ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException || ex is OperationCanceledException;

		public void Dispose()
		{
			lock(streams) {
				disposed = true;
				foreach(var stream in streams)
					stream.Dispose();
				streams.Clear();
			}
		}
	}
}

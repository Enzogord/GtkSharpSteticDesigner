using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GtkSharpSteticDesigner.App
{
	public enum AgentConnection { NoClaude, None, Connected, OtherFile, OtherScope, Unknown }

	/// <summary>
	/// Keeps the server for agents in a place that does not depend on where the designer is, and registers it in Claude Code with the commands of Claude Code itself.
	/// </summary>
	public sealed class AgentServer
	{
		public const string Name = "gtksharp-stetic-designer";
		/// <summary>The server was registered under this name before. A connection under it is removed, so that the agent does not get two servers.</summary>
		private const string FormerName = "stetic-designer";
		private const string Program = "stetic-mcp.exe";
		private readonly string source, folder;
		private readonly IDictionary<string, string> environment;

		/// <summary>A connection to the copy in the folder of the former name of the designer is offered to be updated, like any other file.</summary>
		public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GtkSharpSteticDesigner", "mcp");

		public AgentServer() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp"), DefaultFolder) { }

		/// <summary>The environment is added to that of the commands, for tests.</summary>
		internal AgentServer(string source, string folder, string claude = null, IDictionary<string, string> environment = null)
		{
			this.source = source;
			this.folder = folder;
			this.environment = environment ?? new Dictionary<string, string>();
			Claude = claude ?? FindClaude((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
				.Concat(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm") }));
		}

		/// <summary>The program of Claude Code, null if it was not found.</summary>
		public string Claude { get; }
		public string File => Path.Combine(folder, Program);

		internal static string FindClaude(IEnumerable<string> folders) =>
			folders.Select(f => f.Trim().Trim('"')).Where(f => f.Length > 0 && f.IndexOfAny(Path.GetInvalidPathChars()) < 0)
				.SelectMany(f => new[] { "claude.exe", "claude.cmd" }.Select(n => Path.Combine(f, n))).FirstOrDefault(System.IO.File.Exists);

		/// <summary>Copies the server of this version. A running server cannot be overwritten, but it can be renamed, and it works until its agent ends.</summary>
		public void Install()
		{
			Directory.CreateDirectory(folder);
			foreach(var old in Directory.GetFiles(folder, "*.old")) {
				try {
					System.IO.File.Delete(old);
				} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
					// Still running
				}
			}
			foreach(var name in new[] { Program, Program + ".config" }) {
				string from = Path.Combine(source, name), to = Path.Combine(folder, name);
				var content = System.IO.File.ReadAllBytes(from);
				if(System.IO.File.Exists(to)) {
					if(System.IO.File.ReadAllBytes(to).SequenceEqual(content))
						continue;
					System.IO.File.Move(to, to + "." + Guid.NewGuid().ToString("N") + ".old");
				}
				System.IO.File.WriteAllBytes(to, content);
			}
		}

		/// <summary>The same is written by hand in the settings of other agents.</summary>
		public string JsonSettings => "{\n  \"mcpServers\": {\n    \"" + Name + "\": {\n      \"command\": " + new JavaScriptSerializer().Serialize(File) + "\n    }\n  }\n}";
		/// <summary>A TOML string escapes the same characters as a JSON string.</summary>
		public string TomlSettings => "[mcp_servers." + Name + "]\ncommand = " + new JavaScriptSerializer().Serialize(File);

		public sealed class State
		{
			public AgentConnection Connection;
			/// <summary>The file the agent starts now, or the message of Claude Code.</summary>
			public string Details = "";
		}

		public async Task<State> FindStateAsync()
		{
			if(Claude == null)
				return new State { Connection = AgentConnection.NoClaude };
			var answer = await RunAsync("mcp", "get", Name);
			var command = Regex.Match(answer.Item2, @"^\s*Command: *(.*?)\s*$", RegexOptions.Multiline);
			if(answer.Item1 != 0 || !command.Success)
				return new State { Connection = answer.Item2.Contains("No MCP server named") ? AgentConnection.None : AgentConnection.Unknown, Details = answer.Item2.Trim() };
			string file = command.Groups[1].Value;
			return new State {
				Details = file,
				Connection = !Regex.IsMatch(answer.Item2, @"^\s*Scope: *User", RegexOptions.Multiline) ? AgentConnection.OtherScope
					: file.Equals(File, StringComparison.OrdinalIgnoreCase) ? AgentConnection.Connected : AgentConnection.OtherFile
			};
		}

		/// <summary>Returns the problem, or null if the server is registered for all projects of the user.</summary>
		public async Task<string> ConnectAsync()
		{
			try {
				await Task.Run(() => Install());
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				return "The server could not be copied to " + folder + ": " + ex.Message;
			}
			var state = await FindStateAsync();
			if(state.Connection == AgentConnection.Connected) {
				await RemoveFormerAsync();
				return null;
			}
			if(state.Connection == AgentConnection.OtherFile && await DisconnectAsync() is string problem)
				return problem;
			var added = await RunAsync("mcp", "add", "--scope", "user", Name, "--", File);
			if(added.Item1 == 0) {
				await RemoveFormerAsync();
				return null;
			}
			if(state.Connection == AgentConnection.OtherFile)
				await RunAsync("mcp", "add", "--scope", "user", Name, "--", state.Details);
			return Problem(added);
		}

		private async Task RemoveFormerAsync()
		{
			var answer = await RunAsync("mcp", "get", FormerName);
			// The name may be taken by a server of somebody else
			if(answer.Item1 == 0 && Regex.IsMatch(answer.Item2, @"^\s*Command:.*\b" + Regex.Escape(Program) + @"\s*$", RegexOptions.Multiline))
				await RunAsync("mcp", "remove", "--scope", "user", FormerName);
		}

		public async Task<string> DisconnectAsync()
		{
			var answer = await RunAsync("mcp", "remove", "--scope", "user", Name);
			return answer.Item1 == 0 ? null : Problem(answer);
		}

		private static string Problem(Tuple<int, string> answer) => "Claude Code reports: " + (answer.Item2.Trim().Length > 0 ? answer.Item2.Trim() : "error " + answer.Item1);

		private Task<Tuple<int, string>> RunAsync(params string[] arguments) => Task.Run(() => {
			var start = new ProcessStartInfo(Claude, string.Join(" ", arguments.Select(a => a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a))) {
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
				// In a project folder its own settings would be taken into account
				WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
			};
			foreach(var pair in environment)
				start.EnvironmentVariables[pair.Key] = pair.Value;
			try {
				using(var process = Process.Start(start)) {
					process.StandardInput.Close();
					Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
					if(!process.WaitForExit(60000)) {
						process.Kill();
						return Tuple.Create(-1, "no answer in a minute");
					}
					return Tuple.Create(process.ExitCode, output.Result + errors.Result);
				}
			} catch(Exception ex) when(ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
				return Tuple.Create(-1, ex.Message);
			}
		});
	}
}

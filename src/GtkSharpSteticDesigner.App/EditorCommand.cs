using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The command of a code editor: a program and its arguments with {file} and {line} in them.</summary>
	public static class EditorCommand
	{
		/// <summary>The program and the arguments that open a file at a line.</summary>
		public static Tuple<string, string> For(string command, string file, int line)
		{
			command = (command ?? "").Trim();
			if(command.Length == 0)
				return Tuple.Create(file, "");
			int end = command[0] == '"' ? command.IndexOf('"', 1) : command.IndexOf(' ');
			string program = end < 0 ? command : command.Substring(0, end).TrimStart('"'), arguments = end < 0 ? "" : command.Substring(end + 1).Trim();
			return Tuple.Create(program.Trim('"'), arguments.Replace("{file}", file).Replace("{line}", line.ToString()));
		}

		/// <summary>Commands of the known editors by name.</summary>
		public static IReadOnlyList<KeyValuePair<string, string>> Known()
		{
			var result = new List<KeyValuePair<string, string>> {
				new KeyValuePair<string, string>("Program associated with .cs files", ""),
				new KeyValuePair<string, string>("JetBrains Rider", "\"" + (FindRider() ?? "rider64.exe") + "\" --line {line} \"{file}\""),
				new KeyValuePair<string, string>("Visual Studio Code", "code -g \"{file}:{line}\""),
				// Visual Studio cannot be told the line from the command line
				new KeyValuePair<string, string>("Visual Studio", "devenv.exe /edit \"{file}\"")
			};
			return result;
		}

		private static string FindRider()
		{
			var folders = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") };
			try {
				return folders.SelectMany(f => new[] { f, Path.Combine(f, "JetBrains") }).Where(Directory.Exists)
					.SelectMany(f => Directory.GetDirectories(f, "*Rider*")).Select(d => Path.Combine(d, @"bin\rider64.exe")).Where(File.Exists)
					.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				return null;
			}
		}
	}
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The state of a file in git. A file can be in several states, for example staged and then modified again.</summary>
	[Flags]
	public enum GitState { None = 0, Modified = 1, Added = 2, Deleted = 4, Staged = 8 }

	/// <summary>Reads the state of files from git. It never changes the repository, not even the index.</summary>
	public static class GitFiles
	{
		private const int Timeout = 20000;

		/// <summary>The changed files of the folders by full path. Folders outside of a repository have none.</summary>
		public static Dictionary<string, GitState> Read(IEnumerable<string> folders)
		{
			var result = new Dictionary<string, GitState>(StringComparer.OrdinalIgnoreCase);
			// A submodule is a repository of its own
			foreach(var group in folders.GroupBy(FindRoot, StringComparer.OrdinalIgnoreCase).Where(g => g.Key != null))
				foreach(var file in Parse(Run(group.Key, group)))
					result[Path.GetFullPath(Path.Combine(group.Key, file.Key))] = file.Value;
			return result;
		}

		/// <summary>The file as the last commit has it. Empty if the commit does not have it, null outside of a repository.</summary>
		public static byte[] Committed(string file)
		{
			var folder = Path.GetDirectoryName(Path.GetFullPath(file));
			if(!Directory.Exists(folder) || FindRoot(folder) == null)
				return null;
			string name = Path.GetFileName(file);
			var listed = Output(folder, "ls-tree HEAD -- \"" + name + "\"");
			return listed == null ? null : listed.Length == 0 ? new byte[0] : Output(folder, "cat-file blob \"HEAD:./" + name + "\"");
		}

		private static byte[] Output(string folder, string command)
		{
			var info = new ProcessStartInfo("git", "--no-optional-locks -c core.fsmonitor=false " + command) {
				WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
			};
			try {
				using(var process = Process.Start(info)) {
					process.ErrorDataReceived += (s, e) => { };
					process.BeginErrorReadLine();
					var bytes = new MemoryStream();
					var output = process.StandardOutput.BaseStream.CopyToAsync(bytes);
					if(!output.Wait(Timeout) || !process.WaitForExit(Timeout)) {
						try {
							process.Kill();
						} catch(InvalidOperationException) {
							// It has just finished
						}
						return null;
					}
					return process.ExitCode == 0 ? bytes.ToArray() : null;
				}
			} catch(Win32Exception) {
				return null;
			}
		}

		/// <summary>Changes when git has to be asked again because of a commit, a checkout or a change of the index.</summary>
		public static string Stamp(IEnumerable<string> folders)
		{
			var files = folders.Select(FindRoot).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).Select(GitFolder)
				.SelectMany(g => new[] { "index", "HEAD", @"logs\HEAD" }.Select(n => new FileInfo(Path.Combine(g, n))));
			return string.Join("|", files.Select(f => f.Exists ? f.LastWriteTimeUtc.Ticks + " " + f.Length : ""));
		}

		/// <summary>Parses the output of "git status --porcelain=v1 -z --no-renames".</summary>
		public static Dictionary<string, GitState> Parse(string output)
		{
			var result = new Dictionary<string, GitState>();
			foreach(var line in output.Split('\0').Where(l => l.Length > 3)) {
				string file = line.Substring(3);
				result.TryGetValue(file, out var state);
				result[file] = state | State(line[0], line[1]);
			}
			return result;
		}

		private static GitState State(char index, char tree)
		{
			if(index == '?')
				return GitState.Added;
			if(index == '!')
				return GitState.None;
			// An unresolved merge
			if(index == 'U' || tree == 'U' || index == tree && (index == 'A' || index == 'D'))
				return GitState.Modified;
			return Kind(index) | Kind(tree) | (index == ' ' ? GitState.None : GitState.Staged);
		}

		private static GitState Kind(char letter) => letter == ' ' ? GitState.None : letter == 'A' ? GitState.Added : letter == 'D' ? GitState.Deleted : GitState.Modified;

		private static string FindRoot(string folder)
		{
			for(var current = new DirectoryInfo(folder); current != null; current = current.Parent)
				if(Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git")))
					return current.FullName;
			return null;
		}

		private static string GitFolder(string root)
		{
			string path = Path.Combine(root, ".git");
			if(!File.Exists(path))
				return path;
			string text = File.ReadAllText(path).Trim();
			return Path.GetFullPath(Path.Combine(root, text.StartsWith("gitdir:") ? text.Substring(7).Trim() : ".git"));
		}

		private static string Run(string root, IEnumerable<string> folders)
		{
			// Without optional locks a status never gets in the way of git commands of the user. With core.fsmonitor it could start
			// a background process of git that keeps our output pipe open, and reading would never end
			var info = new ProcessStartInfo("git", "--no-optional-locks -c core.fsmonitor=false status --porcelain=v1 -z --no-renames --untracked-files=all -- " + string.Join(" ", folders.Select(f => "\"" + f.TrimEnd('\\', '/') + "\""))) {
				WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
			};
			try {
				using(var process = Process.Start(info)) {
					process.ErrorDataReceived += (s, e) => { };
					process.BeginErrorReadLine();
					var output = process.StandardOutput.ReadToEndAsync();
					if(!output.Wait(Timeout) || !process.WaitForExit(Timeout)) {
						try {
							process.Kill();
						} catch(InvalidOperationException) {
							// It has just finished
						}
						return "";
					}
					return process.ExitCode == 0 ? output.Result : "";
				}
			} catch(Win32Exception) {
				// Git is not installed
				return "";
			}
		}
	}
}

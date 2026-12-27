using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>
	/// Opens a file in a Visual Studio that is already running. "devenv /edit" reaches only windows of its own version and cannot be told the
	/// line, so the running ones are asked through their automation.
	/// </summary>
	public static class VisualStudio
	{
		private const int CallRejected = unchecked((int)0x80010001), RetryLater = unchecked((int)0x8001010A);

		/// <summary>How the running instances are named for other programs. Replaced in tests.</summary>
		internal static string Prefix = "!VisualStudio.DTE.";

		public static bool IsStudio(string program) => Path.GetFileNameWithoutExtension(program).Equals("devenv", StringComparison.OrdinalIgnoreCase);

		/// <summary>False if no Visual Studio is running or it did not answer: then it is started as usual.</summary>
		public static Task<bool> OpenAsync(string file, int line)
		{
			var result = new TaskCompletionSource<bool>();
			var thread = new Thread(() => {
				try {
					result.SetResult(Open(file, line));
				} catch(Exception ex) when(ex is COMException || ex is TargetInvocationException || ex is MissingMethodException || ex is InvalidCastException) {
					result.SetResult(false);
				}
			}) { IsBackground = true };
			thread.SetApartmentState(ApartmentState.STA);
			thread.Start();
			return result.Task;
		}

		private static bool Open(string file, int line)
		{
			// The window with the solution of the file is preferred, then any
			var studio = Running().Select(s => new { Studio = s, Folder = SolutionFolder(s) })
				.OrderByDescending(s => s.Folder.Length > 0 && file.StartsWith(s.Folder + "\\", StringComparison.OrdinalIgnoreCase) ? s.Folder.Length : 0)
				.Select(s => s.Studio).FirstOrDefault();
			if(studio == null)
				return false;
			Call(Get(studio, "ItemOperations"), "OpenFile", file);
			var document = Get(studio, "ActiveDocument");
			Call(Get(document, "Selection"), "GotoLine", line, false);
			try {
				var window = Get(studio, "MainWindow");
				Call(window, "Activate");
				SetForegroundWindow(new IntPtr(Convert.ToInt64(Get(window, "HWnd"))));
			} catch(Exception ex) when(ex is COMException || ex is TargetInvocationException || ex is MissingMethodException) {
				// The file is open, only the window stays behind
			}
			return true;
		}

		private static string SolutionFolder(object studio)
		{
			try {
				string solution = Get(Get(studio, "Solution"), "FullName") as string;
				return string.IsNullOrEmpty(solution) ? "" : Path.GetDirectoryName(solution);
			} catch(Exception ex) when(ex is COMException || ex is TargetInvocationException) {
				return "";
			}
		}

		private static IEnumerable<object> Running()
		{
			GetRunningObjectTable(0, out var table);
			CreateBindCtx(0, out var context);
			table.EnumRunning(out var monikers);
			var next = new IMoniker[1];
			var found = new List<object>();
			while(monikers.Next(1, next, IntPtr.Zero) == 0) {
				try {
					next[0].GetDisplayName(context, null, out string name);
					if(name.StartsWith(Prefix, StringComparison.Ordinal) && table.GetObject(next[0], out object studio) == 0)
						found.Add(studio);
				} catch(COMException) {
					// Objects of other programs may refuse to tell their names
				}
			}
			return found;
		}

		private static object Get(object target, string name) => Invoke(target, name, BindingFlags.GetProperty);

		private static void Call(object target, string name, params object[] arguments) => Invoke(target, name, BindingFlags.InvokeMethod, arguments);

		/// <summary>A busy Visual Studio rejects calls for a moment.</summary>
		private static object Invoke(object target, string name, BindingFlags kind, params object[] arguments)
		{
			for(int attempt = 0; ; attempt++) {
				try {
					return target.GetType().InvokeMember(name, kind, null, target, arguments);
				} catch(Exception ex) when(attempt < 20 && ((ex.InnerException ?? ex) is COMException com) && (com.HResult == CallRejected || com.HResult == RetryLater)) {
					Thread.Sleep(250);
				}
			}
		}

		[DllImport("ole32.dll")]
		private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

		[DllImport("ole32.dll")]
		private static extern int CreateBindCtx(int reserved, out IBindCtx context);

		[DllImport("user32.dll")]
		private static extern bool SetForegroundWindow(IntPtr window);
	}
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Stand-ins for running instances are put where Visual Studio puts itself.</summary>
	public class VisualStudioTests
	{
		[ComVisible(true)]
		public class Studio
		{
			public Studio(string solution, List<string> calls)
			{
				Solution = new Part { FullName = solution };
				ItemOperations = ActiveDocument = MainWindow = new Part { Calls = calls, Name = solution };
			}

			public Part Solution { get; }
			public Part ItemOperations { get; }
			public Part ActiveDocument { get; }
			public Part MainWindow { get; }
		}

		[ComVisible(true)]
		public class Part
		{
			public List<string> Calls;
			public string Name;
			public string FullName { get; set; }
			public Part Selection => this;
			public int HWnd => 0;
			public void OpenFile(string file) => Calls.Add(Name + " opens " + file);
			public void GotoLine(int line, bool select) => Calls.Add("line " + line);
			public void Activate() => Calls.Add("shown");
		}

		[DllImport("ole32.dll")]
		private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

		[DllImport("ole32.dll", CharSet = CharSet.Unicode)]
		private static extern int CreateItemMoniker(string delimiter, string item, out IMoniker moniker);

		[Test, Apartment(ApartmentState.STA)]
		public void TheWindowWithTheSolutionOfTheFileIsUsed()
		{
			string prefix = VisualStudio.Prefix;
			VisualStudio.Prefix = "!StudioTest" + Guid.NewGuid().ToString("N") + ".";
			GetRunningObjectTable(0, out var table);
			var registered = new List<int>();
			var calls = new List<string>();
			try {
				Assert.That(Open(@"C:\b\src\View.cs"), Is.False, "nothing is running");
				foreach(var solution in new[] { @"C:\a\A.sln", @"C:\b\B.sln" }) {
					CreateItemMoniker("!", VisualStudio.Prefix.TrimStart('!') + registered.Count, out var moniker);
					registered.Add(table.Register(1, new Studio(solution, calls), moniker));
				}
				Assert.That(Open(@"C:\b\src\View.cs"), Is.True);
				Assert.That(calls, Is.EqualTo(new[] { @"C:\b\B.sln opens C:\b\src\View.cs", "line 7", "shown" }));
			} finally {
				foreach(var cookie in registered)
					table.Revoke(cookie);
				VisualStudio.Prefix = prefix;
			}
		}

		private static bool Open(string file)
		{
			var task = VisualStudio.OpenAsync(file, 7);
			WindowPicture.Wait(task);
			return task.Result;
		}

		[Test]
		public void OnlyDevenvIsVisualStudio()
		{
			Assert.That(VisualStudio.IsStudio("devenv.exe") && VisualStudio.IsStudio(@"C:\VS\devenv"));
			Assert.That(VisualStudio.IsStudio("code") || VisualStudio.IsStudio("rider64.exe") || VisualStudio.IsStudio(@"C:\View.cs"), Is.False);
		}
	}
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>The processes the designer starts end with it, whatever happens to it.</summary>
	[Apartment(ApartmentState.STA)]
	public class ProcessTests
	{
		/// <summary>The processes started by this one, by the names of the designer's programs.</summary>
		private static List<Process> StartedBy(int parent)
		{
			using(var search = new ManagementObjectSearcher("SELECT ProcessId, Name FROM Win32_Process WHERE ParentProcessId = " + parent))
			using(var found = search.Get())
				return found.Cast<ManagementObject>().Where(p => ((string)p["Name"]).StartsWith("stetic-")).Select(p => {
					try {
						return Process.GetProcessById((int)(uint)p["ProcessId"]);
					} catch(ArgumentException) {
						return null;
					}
				}).Where(p => p != null).ToList();
		}

		/// <summary>The names of those that do not end. They are ended here, so that nothing stays after the test.</summary>
		private static string[] Remaining(IEnumerable<Process> processes)
		{
			var remaining = processes.Where(p => !p.WaitForExit(10000)).ToList();
			var names = remaining.Select(p => p.ProcessName).ToArray();
			foreach(var process in remaining)
				process.Kill();
			return names;
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void C1ClosedDesignerLeavesNothing()
		{
			using(var samples = new Samples()) {
				List<Process> started;
				using(var designer = new Designer(samples.Settings)) {
					designer.Open(samples.First);
					designer.Show("App.Table");
					Designer.Wait(designer.Model.PreviewAsync(PreviewSets.Usual, -20000));
					Assert.That(designer.Model.IsPreviewShown, designer.Model.Error);
					started = StartedBy(Process.GetCurrentProcess().Id);
					Assert.That(started.Count, Is.EqualTo(2), "the picture and the preview");
				}
				Assert.That(Remaining(started), Is.Empty);
			}
		}

		[TestCase("preview", 2)]
		[TestCase("rename", 2)]
		public void C2KilledDesignerLeavesNothing(string work, int count)
		{
			using(var samples = new Samples())
			using(var designer = Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location, "\"" + samples.Settings + "\" \"" + samples.First + "\" " + work) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) {
				var started = new List<Process>();
				try {
					Assert.That(designer.StandardOutput.ReadLine(), Is.EqualTo("ready"));
					for(int i = 0; i < 200 && started.Count < count; i++)
						started = StartedBy(designer.Id);
					Assert.That(started.Select(p => p.ProcessName), Is.EquivalentTo(new[] { "stetic-render", work == "rename" ? "stetic-rename" : "stetic-render" }));
				} finally {
					designer.Kill();
					designer.WaitForExit();
				}
				Assert.That(Remaining(started), Is.Empty);
			}
		}

		[Test, RequiresThread(ApartmentState.STA)]
		public void C3CancelledSearchLeavesNothing()
		{
			using(var samples = new Samples())
			using(var designer = new Designer(samples.Settings)) {
				designer.Open(samples.First);
				designer.Show("App.Large");
				var rename = designer.Model.NewRename(designer.Model.CurrentItem, "Larger");
				var started = new Dictionary<int, Process>();
				int cancelled = 0;
				var measured = Measurement.Run("C3 cancelled search for a new name", 20, i => {
					using(var cancel = new CancellationTokenSource()) {
						var search = designer.Model.FindRenameAsync(rename, cancel.Token);
						Designer.Pause(i * 37 % 400);
						foreach(var process in StartedBy(Process.GetCurrentProcess().Id).Where(p => p.ProcessName == "stetic-rename"))
							started[process.Id] = process;
						cancel.Cancel();
						try {
							Designer.Wait(search);
						} catch(OperationCanceledException) {
							cancelled++;
						}
					}
				}, warmUp: 2, step: 5, settle: Designer.Idle);
				TestContext.WriteLine("Seen: " + started.Count + ", cancelled: " + cancelled);
				Assert.That(started, Is.Not.Empty);
				Assert.That(cancelled, Is.GreaterThan(10));
				Assert.That(Remaining(started.Values), Is.Empty);
				measured.AssertObjects();
			}
		}
	}
}

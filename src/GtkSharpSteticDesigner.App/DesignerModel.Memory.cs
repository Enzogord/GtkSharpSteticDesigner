using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Nothing of a closed solution may stay: with its markup and libraries it takes hundreds of megabytes.</summary>
	public sealed partial class DesignerModel
	{
		private void ForgetClosed()
		{
			agentViews.RemoveWhere(v => !projects.Contains(v.Item1));
			agentQuestions.RemoveAll(q => !projects.Contains(q.Project));
			foreach(var key in agentUndone.Keys.Where(k => !projects.Contains(k.Item1)).ToList())
				agentUndone.Remove(key);
			var open = new HashSet<string>(SteticFiles, StringComparer.OrdinalIgnoreCase);
			foreach(var file in committedDocuments.Keys.Where(f => !open.Contains(f)).ToList())
				committedDocuments.Remove(file);
			committedView = committedMarkup = committedCode = null;
			foreach(var key in beforeSave.Keys.Where(k => !open.Contains(k.Item1)).ToList())
				beforeSave.Remove(key);
			pendingLibraries = pendingLibraries.Where(p => projects.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
			changedFiles.RemoveAll(c => !projects.Contains(c.Item1));
			ReleaseMemory();
		}

		/// <summary>
		/// The libraries read for type information are kept in native memory, which the garbage collector does not count, so it may not
		/// free them for a long time. They are not disposed at once, because a background task may still use them.
		/// </summary>
		private static void ReleaseMemory() => Task.Run(() => {
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
		});
	}
}

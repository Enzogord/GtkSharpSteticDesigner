using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>How far a long work with all views has got. Background tasks only count, the window reads the numbers from time to time.</summary>
	public sealed class LoadingProgress
	{
		private sealed class Stage
		{
			public string Text;
			public int Total, Done;
			public double From, To;
		}

		private volatile Stage stage;

		internal LoadingProgress(string text, int total, double from, double to) => Start(text, total, from, to);

		/// <summary>The stage takes a part of the whole bar.</summary>
		internal void Start(string text, int total, double from, double to) => stage = new Stage { Text = text, Total = total, From = from, To = to };

		/// <summary>The number of steps is known only after the work has begun.</summary>
		internal void Expect(int total) => stage = new Stage { Text = stage.Text, Total = total, From = stage.From, To = stage.To };

		internal void Step(int count = 1) => Interlocked.Add(ref stage.Done, count);

		/// <summary>From 0 to 1.</summary>
		public double Value
		{
			get {
				var now = stage;
				return now.Total == 0 ? now.From : now.From + (now.To - now.From) * Math.Min(now.Done, now.Total) / now.Total;
			}
		}

		public string Text
		{
			get {
				var now = stage;
				return now.Total == 0 ? now.Text + "..." : now.Text + ": " + Math.Min(now.Done, now.Total) + " of " + now.Total;
			}
		}
	}

	public sealed partial class DesignerModel
	{
		/// <summary>The part of the bar for reading the files, the rest is for the views.</summary>
		private const double Opened = 0.1, Processed = 0.85;

		private LoadingProgress comparing;

		/// <summary>The work with all views that is going on, null if there is none. Changes are reported when a stage begins and at the end.</summary>
		public LoadingProgress Loading { get; private set; }

		private LoadingProgress BeginLoading(string text, int total, double from, double to)
		{
			Loading = new LoadingProgress(text, total, from, to);
			Changed(nameof(Loading));
			return Loading;
		}

		private void Continue(LoadingProgress progress, string text, int total, double from, double to)
		{
			if(progress == null)
				return;
			progress.Start(text, total, from, to);
			if(progress == Loading)
				Changed(nameof(Loading));
		}

		private void EndLoading(LoadingProgress progress)
		{
			if(progress == null || progress != Loading)
				return;
			Loading = null;
			Changed(nameof(Loading));
		}

		/// <summary>After opening: the marks of git are known at once, and generating the code of all views to compare it takes a few seconds for a big solution.</summary>
		public async Task ProcessViewsAsync()
		{
			int count = projects.Sum(p => p.Document.Views.Count);
			var progress = projects.All(p => p.Accepted != null) ? null : BeginLoading("Reading the state in git", 0, Opened, Opened);
			try {
				await RefreshMarksAsync();
				Continue(progress, "Processing views", count, Opened, Processed);
				await RememberCodeAsync(progress);
				Continue(progress, "Comparing the code", count, Processed, 1);
				comparing = progress;
				await RefreshMarksAsync();
				// The regular check may be doing it
				while(progress != null && marking && !disposed)
					await Task.Delay(20);
			} finally {
				if(comparing == progress)
					comparing = null;
				EndLoading(progress);
			}
		}
	}
}

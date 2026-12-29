using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The version of the open view that changes are shown against: the last commit or the last save.</summary>
	public sealed partial class DesignerModel
	{
		private bool compareWithCommit = true;
		private string committedView, committedMarkup, committedCode;
		/// <summary>Committed files by path with the state of the repository they were read in.</summary>
		private readonly Dictionary<string, Tuple<string, SteticDocument>> committedDocuments = new Dictionary<string, Tuple<string, SteticDocument>>(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// The markup and the code of a view as they were before it was written the last time, by path of gui.stetic and view.
		/// They are known until the window is closed.
		/// </summary>
		private readonly Dictionary<Tuple<string, string>, Tuple<string, string>> beforeSave = new Dictionary<Tuple<string, string>, Tuple<string, string>>();

		private Tuple<string, string> BeforeLastSave => CurrentView != null && project != null && beforeSave.TryGetValue(Tuple.Create(SteticFile, CurrentView), out var earlier) ? earlier : null;

		/// <summary>Taken before the files are written.</summary>
		private Tuple<string, string> Stored(OpenedProject opened, string view)
		{
			string file = CodeFile(opened, view);
			return Tuple.Create("  " + opened.Document.FindView(view).SavedMarkup, File.Exists(file) ? File.ReadAllText(file) : "");
		}

		private bool IsCommittedRead => CurrentView != null && committedView == CurrentView;

		/// <summary>False for files outside of git.</summary>
		public bool HasCommittedMarkup => IsCommittedRead && committedMarkup != null;
		public bool HasCommittedCode => IsCommittedRead && committedCode != null;
		/// <summary>The chosen version, files outside of git are compared with the last save anyway.</summary>
		public bool CompareWithCommit => compareWithCommit;

		/// <summary>Files outside of git are compared with the last save.</summary>
		public string BaselineMarkupText => compareWithCommit && HasCommittedMarkup ? committedMarkup : BeforeLastSave?.Item1 ?? SavedMarkupText;
		public string BaselineCodeText => compareWithCommit && HasCommittedCode ? committedCode : BeforeLastSave?.Item2 ?? SavedCodeText;

		public void SetCompareWithCommit(bool value)
		{
			compareWithCommit = value;
			ShowBaseline();
		}

		private readonly SemaphoreSlim baselineTurn = new SemaphoreSlim(1);
		private int baselineCheck;

		/// <summary>Git is asked once at a time: many quick edits need only the answer to the last one.</summary>
		internal async Task LoadBaselineAsync()
		{
			int check = ++baselineCheck;
			await baselineTurn.WaitAsync();
			try {
				if(check == baselineCheck)
					await ReadBaselineAsync();
			} finally {
				baselineTurn.Release();
			}
		}

		private async Task ReadBaselineAsync()
		{
			if(CurrentView == null || project == null)
				return;
			string view = CurrentView, stetic = SteticFile, codeFile = CodeFile(project, view);
			committedDocuments.TryGetValue(stetic, out var cached);
			var result = await Task.Run(() => {
				string stamp = GitFiles.Stamp(new[] { Path.GetDirectoryName(stetic) });
				var document = cached;
				if(document == null || document.Item1 != stamp) {
					byte[] bytes = GitFiles.Committed(stetic);
					SteticDocument parsed = null;
					try {
						parsed = bytes == null ? null : bytes.Length == 0 ? SteticDocument.Parse("<stetic-interface />") : SteticDocument.Parse(bytes);
					} catch(Exception ex) when(IsFileProblem(ex) || ex is DecoderFallbackException) {
						// The committed version is broken, the saved one is compared with
					}
					document = Tuple.Create(stamp, parsed);
				}
				byte[] code = GitFiles.Committed(codeFile);
				return Tuple.Create(document, code == null ? null : Encoding.UTF8.GetString(code).TrimStart('\uFEFF'));
			});
			if(disposed || view != CurrentView || stetic != SteticFile)
				return;
			committedDocuments[stetic] = result.Item1;
			var committed = result.Item1.Item2;
			string markup = committed == null ? null : committed.FindView(view) is SteticView found ? "  " + found.SavedMarkup : "";
			if(committedView == view && committedMarkup == markup && committedCode == result.Item2)
				return;
			committedView = view;
			committedMarkup = markup;
			committedCode = result.Item2;
			ShowBaseline();
		}

		private void ShowBaseline() => Changed(nameof(BaselineMarkupText));
	}
}

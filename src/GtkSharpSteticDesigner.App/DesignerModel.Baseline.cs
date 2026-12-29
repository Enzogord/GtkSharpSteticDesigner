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
		private bool compareWithCommit;
		private string committedView, committedMarkup, committedCode;
		/// <summary>Committed files by path with the state of the repository they were read in.</summary>
		private readonly Dictionary<string, Tuple<string, SteticDocument>> committedDocuments = new Dictionary<string, Tuple<string, SteticDocument>>(StringComparer.OrdinalIgnoreCase);

		private bool IsCommittedRead => CurrentView != null && committedView == CurrentView;

		/// <summary>False for files outside of git.</summary>
		public bool HasCommittedMarkup => IsCommittedRead && committedMarkup != null;
		public bool HasCommittedCode => IsCommittedRead && committedCode != null;
		/// <summary>The chosen version, files outside of git are compared with the last save anyway.</summary>
		public bool CompareWithCommit => compareWithCommit;

		/// <summary>Files outside of git are compared with the last save.</summary>
		public string BaselineMarkupText => compareWithCommit && HasCommittedMarkup ? committedMarkup : SavedMarkupText;
		/// <summary>
		/// The last save is the code of the saved markup and not the file: a file written by another tool differs without any edits of the user.
		/// A committed file that differs only in comments and formatting has no changes either.
		/// </summary>
		public string BaselineCodeText => !(compareWithCommit && HasCommittedCode) ? savedDesignCode : IsCommittedCodeSame ? CodeText : committedCode;

		/// <summary>The code of the open view generated from its markup on disk.</summary>
		private string savedDesignCode;

		private Tuple<string, string, bool> comparedCommitted;

		private bool IsCommittedCodeSame
		{
			get {
				if(comparedCommitted == null || comparedCommitted.Item1 != committedCode || comparedCommitted.Item2 != CodeText)
					comparedCommitted = Tuple.Create(committedCode, CodeText, committedCode.Length > 0 && CodeComparer.Differences(committedCode, CodeText).Count == 0);
				return comparedCommitted.Item3;
			}
		}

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

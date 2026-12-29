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
	/// <summary>Two kinds of changes of the open view: unsaved ones, and those that are saved but not committed.</summary>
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
		/// <summary>The saved changes are chosen. Files outside of git have only unsaved ones anyway.</summary>
		public bool CompareWithCommit => compareWithCommit;

		private bool ShowsSavedMarkup => compareWithCommit && HasCommittedMarkup;
		private bool ShowsSavedCode => compareWithCommit && HasCommittedCode;

		/// <summary>The text that the changes lead to: that of the files for saved changes, the current one for unsaved.</summary>
		public string ShownMarkupText => ShowsSavedMarkup ? SavedMarkupText : MarkupText;
		public string ShownCodeText => ShowsSavedCode ? SavedCodeText ?? "" : CodeText;

		/// <summary>The text that the changes are shown against.</summary>
		public string BaselineMarkupText => ShowsSavedMarkup ? committedMarkup : SavedMarkupText;
		/// <summary>
		/// Unsaved changes are shown against the code of the saved markup and not the file: a file written by another tool differs without any edits
		/// of the user. A saved file that differs from the committed one only in comments and formatting has no changes either.
		/// </summary>
		public string BaselineCodeText => !ShowsSavedCode ? savedDesignCode : IsCommittedCodeSame ? ShownCodeText : committedCode;

		/// <summary>The code of the open view generated from its markup on disk.</summary>
		private string savedDesignCode;

		private Tuple<string, string, bool> comparedCommitted;

		private bool IsCommittedCodeSame
		{
			get {
				if(comparedCommitted == null || comparedCommitted.Item1 != committedCode || comparedCommitted.Item2 != SavedCodeText)
					comparedCommitted = Tuple.Create(committedCode, SavedCodeText, committedCode.Length > 0 && SavedCodeText != null && CodeComparer.Differences(committedCode, SavedCodeText).Count == 0);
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
				return Tuple.Create(document, code == null ? null : Encoding.UTF8.GetString(code).TrimStart('\uFEFF'), File.Exists(codeFile) ? File.ReadAllText(codeFile) : null);
			});
			if(disposed || view != CurrentView || stetic != SteticFile)
				return;
			committedDocuments[stetic] = result.Item1;
			var committed = result.Item1.Item2;
			string markup = committed == null ? null : committed.FindView(view) is SteticView found ? "  " + found.SavedMarkup : "";
			// Until the code is generated there is nothing to replace, and the check of the code reads the file itself
			string saved = codeView == view && CodeText.Length > 0 ? result.Item3 : SavedCodeText;
			if(committedView == view && committedMarkup == markup && committedCode == result.Item2 && SavedCodeText == saved)
				return;
			SavedCodeText = saved;
			committedView = view;
			committedMarkup = markup;
			committedCode = result.Item2;
			ShowBaseline();
		}

		private void ShowBaseline() => Changed(nameof(BaselineMarkupText));
	}
}

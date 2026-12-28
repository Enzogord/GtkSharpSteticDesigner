using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The version of the open view that changes are shown against: the last commit or the last save.</summary>
	public sealed partial class DesignerModel
	{
		private bool compareWithCommit = true, showChanges = true;
		private string committedView, committedMarkup, committedCode;
		/// <summary>Committed files by path with the state of the repository they were read in.</summary>
		private readonly Dictionary<string, Tuple<string, SteticDocument>> committedDocuments = new Dictionary<string, Tuple<string, SteticDocument>>(StringComparer.OrdinalIgnoreCase);

		private bool HasCommitted => compareWithCommit && CurrentView != null && committedView == CurrentView;

		/// <summary>Files outside of git are compared with the last save.</summary>
		public string BaselineMarkupText => HasCommitted && committedMarkup != null ? committedMarkup : SavedMarkupText;
		public string BaselineCodeText => HasCommitted && committedCode != null ? committedCode : SavedCodeText;

		public ViewChanges ViewChanges { get; private set; } = ViewChanges.None;

		public Task SetCompareWithCommitAsync(bool value)
		{
			compareWithCommit = value;
			committedView = null;
			ShowBaseline();
			return LoadBaselineAsync();
		}

		/// <summary>Marks of changed elements in the structure and on the picture.</summary>
		public void SetShowChanges(bool value)
		{
			showChanges = value;
			ShowBaseline();
		}

		internal async Task LoadBaselineAsync()
		{
			if(!compareWithCommit || CurrentView == null || project == null)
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

		private void ShowBaseline()
		{
			MarkChanges();
			Changed(nameof(BaselineMarkupText));
		}

		private void MarkChanges()
		{
			var view = CurrentView == null ? null : document?.FindView(CurrentView);
			string baseline = view == null ? null : BaselineMarkupText;
			ViewChanges = !showChanges || view == null || baseline == null ? ViewChanges.None : ViewChanges.Compare(baseline, view.Element);
			foreach(var node in Root?.All() ?? Enumerable.Empty<ElementNode>())
				node.Change = node.IsEmpty || node.Item != null || !ViewChanges.Elements.TryGetValue(node.Id, out var change) ? "" : change == ElementChange.Added ? "new" : "changed";
			Changed(nameof(ViewChanges));
		}
	}
}

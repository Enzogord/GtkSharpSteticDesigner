using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>A place with the old name that the user decides about.</summary>
	public sealed class OptionalEdit
	{
		internal CodeEdit Edit;
		public FileChange File { get; internal set; }
		public MentionKind Kind { get; internal set; }
		public bool IsChosen { get; set; }
		public int Line { get; internal set; }
		public string Text { get; internal set; }
	}

	/// <summary>New contents and maybe a new name of a file.</summary>
	public sealed class FileChange
	{
		private readonly SourceFile source;
		private readonly List<CodeEdit> edits = new List<CodeEdit>();

		internal FileChange(string path)
		{
			Path = NewPath = path;
			source = SourceFile.Read(path);
		}

		public string Path { get; }
		public string NewPath { get; internal set; }
		public bool IsDeleted { get; internal set; }
		public List<OptionalEdit> Options { get; } = new List<OptionalEdit>();
		public string OldText => source.Text;
		public int Count => edits.Count;
		internal string Stamp => source.Stamp;

		internal void Add(IEnumerable<CodeEdit> added)
		{
			foreach(var edit in added) {
				if(edit.Start + edit.Old.Length > source.Text.Length || string.CompareOrdinal(source.Text, edit.Start, edit.Old, 0, edit.Old.Length) != 0)
					throw new EditException("The file has changed meanwhile: " + Path);
				if(edits.All(e => e.Start != edit.Start))
					edits.Add(edit);
			}
		}

		public string NewText
		{
			get {
				var result = new StringBuilder(source.Text);
				foreach(var edit in edits.Concat(Options.Where(o => o.IsChosen).Select(o => o.Edit)).OrderByDescending(e => e.Start))
					result.Remove(edit.Start, edit.Old.Length).Insert(edit.Start, edit.New);
				return result.ToString();
			}
		}

		public bool IsChanged => IsDeleted || NewPath != Path || edits.Count > 0 || Options.Any(o => o.IsChosen);

		/// <summary>Only the removed and the added lines.</summary>
		public IReadOnlyList<DiffLine> Lines => LineDiff.Compare(OldText, NewText).Where(l => l.Change != LineChange.Same).ToList();

		internal byte[] OldBytes => source.Bytes;
		internal byte[] NewBytes => source.With(NewText);
	}

	/// <summary>Changes of several files that are written all or none.</summary>
	public sealed class ChangeSet
	{
		private readonly Dictionary<string, FileChange> files = new Dictionary<string, FileChange>(StringComparer.OrdinalIgnoreCase);

		public IReadOnlyCollection<FileChange> Files => files.Values;
		public IReadOnlyList<OptionalEdit> Options => files.Values.SelectMany(f => f.Options).ToList();
		/// <summary>Errors that the code would get. Nothing may be written then.</summary>
		public IReadOnlyList<string> NewErrors { get; internal set; } = new string[0];
		/// <summary>What the user should know before agreeing.</summary>
		public List<string> Warnings { get; } = new List<string>();
		public bool IsEmpty => files.Values.All(f => !f.IsChanged);

		internal FileChange File(string path)
		{
			if(!files.TryGetValue(path, out var file))
				files[path] = file = new FileChange(path);
			return file;
		}

		/// <summary>Takes the edits found by the compiler, except in the files that will be generated.</summary>
		internal void Add(CodeRenameResult result, Func<string, bool> skips)
		{
			void Check(FileChange file, string stamp)
			{
				if(file.Stamp != stamp)
					throw new EditException("The file has changed meanwhile: " + file.Path);
			}
			foreach(var found in result.Files.Where(f => f.Edits.Count > 0 && !skips(f.Path))) {
				var file = File(found.Path);
				Check(file, found.Stamp);
				file.Add(found.Edits);
			}
			foreach(var group in result.Mentions.Where(m => !skips(m.Path)).GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase)) {
				var file = File(group.Key);
				Check(file, group.First().Stamp);
				foreach(var mention in group) {
					int start = mention.Start == 0 ? 0 : file.OldText.LastIndexOf('\n', mention.Start - 1) + 1, end = file.OldText.IndexOf('\n', mention.Start);
					file.Options.Add(new OptionalEdit {
						File = file, Kind = mention.Kind, Line = file.OldText.Take(start).Count(c => c == '\n') + 1, Text = file.OldText.Substring(start, (end < 0 ? file.OldText.Length : end) - start).Trim(),
						Edit = new CodeEdit { Start = mention.Start, Old = mention.Old, New = mention.New }
					});
				}
			}
		}

		/// <summary>Writes all changed files. If something fails, the files get back their contents and names. The result does the same later.</summary>
		public Action Write()
		{
			if(NewErrors.Count > 0)
				throw new EditException("The code would not compile: " + NewErrors[0]);
			// The markup is the last: until it is written, the project is as it was for the designer
			var changed = files.Values.Where(f => f.IsChanged).OrderBy(f => Order(f.Path)).Select(f => new { File = f, Bytes = f.NewBytes }).ToList();
			foreach(var item in changed) {
				if(!System.IO.File.Exists(item.File.Path) || !System.IO.File.ReadAllBytes(item.File.Path).SequenceEqual(item.File.OldBytes))
					throw new EditException("The file has changed meanwhile: " + item.File.Path);
				if(IsMoved(item.File) && System.IO.File.Exists(item.File.NewPath))
					throw new EditException("The file already exists: " + item.File.NewPath);
			}
			var undo = new Stack<Action>();
			try {
				foreach(var item in changed) {
					string path = item.File.Path, target = item.File.NewPath;
					var old = item.File.OldBytes;
					if(item.File.IsDeleted) {
						System.IO.File.Delete(path);
						undo.Push(() => SafeFile.Write(path, old));
						continue;
					}
					if(IsMoved(item.File)) {
						SafeFile.Write(target, item.Bytes);
						undo.Push(() => System.IO.File.Delete(target));
						System.IO.File.Delete(path);
						undo.Push(() => SafeFile.Write(path, old));
						continue;
					}
					SafeFile.Write(path, item.Bytes);
					undo.Push(() => SafeFile.Write(path, old));
					if(path != target) {
						// Only the case of some letters is different
						System.IO.File.Move(path, target);
						undo.Push(() => System.IO.File.Move(target, path));
					}
				}
			} catch {
				Return(undo);
				throw;
			}
			return () => Return(undo);
		}

		private static void Return(Stack<Action> undo)
		{
			while(undo.Count > 0) {
				try {
					undo.Pop()();
				} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
					// The first error is reported
				}
			}
		}

		private static bool IsMoved(FileChange file) => !file.Path.Equals(file.NewPath, StringComparison.OrdinalIgnoreCase);
		private static int Order(string path) => path.EndsWith(".stetic", StringComparison.OrdinalIgnoreCase) ? 2 : path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
	}
}

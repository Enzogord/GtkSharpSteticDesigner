using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>A replaced piece of a file.</summary>
	public sealed class CodeEdit
	{
		public int Start;
		public string Old, New;
	}

	/// <summary>The replacements in one file.</summary>
	public sealed class CodeFileEdits
	{
		public string Path;
		/// <summary>See SourceFile.Stamp.</summary>
		public string Stamp;
		/// <summary>A part of the class itself is in this file.</summary>
		public bool IsDeclaration;
		public List<CodeEdit> Edits = new List<CodeEdit>();
	}

	public enum MentionKind { Comment, Text, InactiveCode, Unknown }

	/// <summary>The old name in a place that is not a reference for the compiler.</summary>
	public sealed class CodeMention
	{
		public string Path, Stamp, Old, New;
		public int Start;
		public MentionKind Kind;
	}

	/// <summary>A place of the code that uses a class.</summary>
	public sealed class CodeUsage
	{
		public string Path, Text;
		public int Line;
	}

	/// <summary>What to rename in the code: the class of a view, or its elements and event handlers.</summary>
	public sealed class CodeRenameRequest
	{
		/// <summary>The project of the class goes first.</summary>
		public List<CodeProject> Projects = new List<CodeProject>();
		/// <summary>Files of other projects. The compiler does not need them, but they may have the name in texts and comments.</summary>
		public List<string> OtherFiles = new List<string>();
		/// <summary>Folders and files with built libraries, the preferred ones first.</summary>
		public List<string> Libraries = new List<string>();
		/// <summary>The full name of the class.</summary>
		public string Type = "";
		/// <summary>Empty if the class keeps its name.</summary>
		public string NewName = "";
		/// <summary>The class goes to another namespace and keeps its name. Empty otherwise.</summary>
		public string NewNamespace = "";
		/// <summary>The class is going to be deleted: its uses and its files are looked for.</summary>
		public bool IsDelete;
		/// <summary>Old and new names of the members of the class. All of them are renamed at the same time.</summary>
		public List<KeyValuePair<string, string>> Members = new List<KeyValuePair<string, string>>();
		/// <summary>Names of event handlers and classes of their arguments. With them nothing is renamed: the methods are looked for.</summary>
		public List<KeyValuePair<string, string>> Handlers = new List<KeyValuePair<string, string>>();

		public void Write(BinaryWriter writer)
		{
			writer.Write(Projects.Count);
			foreach(var project in Projects)
				project.Write(writer);
			CodeProject.WriteList(writer, OtherFiles);
			CodeProject.WriteList(writer, Libraries);
			writer.Write(Type);
			writer.Write(NewName);
			writer.Write(NewNamespace);
			writer.Write(IsDelete);
			CodeProject.WriteList(writer, Members.SelectMany(m => new[] { m.Key, m.Value }).ToList());
			CodeProject.WriteList(writer, Handlers.SelectMany(m => new[] { m.Key, m.Value }).ToList());
			writer.Flush();
		}

		public static CodeRenameRequest Read(BinaryReader reader)
		{
			var result = new CodeRenameRequest();
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Projects.Add(CodeProject.Read(reader));
			result.OtherFiles = CodeProject.ReadList(reader);
			result.Libraries = CodeProject.ReadList(reader);
			result.Type = reader.ReadString();
			result.NewName = reader.ReadString();
			result.NewNamespace = reader.ReadString();
			result.IsDelete = reader.ReadBoolean();
			var names = CodeProject.ReadList(reader);
			for(int i = 0; i < names.Count; i += 2)
				result.Members.Add(new KeyValuePair<string, string>(names[i], names[i + 1]));
			var handlers = CodeProject.ReadList(reader);
			for(int i = 0; i < handlers.Count; i += 2)
				result.Handlers.Add(new KeyValuePair<string, string>(handlers[i], handlers[i + 1]));
			return result;
		}
	}

	/// <summary>The replacements found by the compiler. Nothing is written yet.</summary>
	public sealed class CodeRenameResult
	{
		/// <summary>Why the rename is not possible, empty if it is.</summary>
		public string Problem = "";
		public List<CodeFileEdits> Files = new List<CodeFileEdits>();
		public List<CodeMention> Mentions = new List<CodeMention>();
		/// <summary>Errors that the code gets because of the new name.</summary>
		public List<string> NewErrors = new List<string>();
		/// <summary>The view model whose view could be found by its old name, empty if there is none.</summary>
		public string ViewModel = "";
		/// <summary>Members that the class does not have in its code.</summary>
		public List<string> Missing = new List<string>();
		/// <summary>Where the requested event handlers are or will be.</summary>
		public List<HandlerPlace> Handlers = new List<HandlerPlace>();
		/// <summary>Where the class that is going to be deleted is used.</summary>
		public List<CodeUsage> Usages = new List<CodeUsage>();

		public void Write(BinaryWriter writer)
		{
			writer.Write(Problem);
			writer.Write(Files.Count);
			foreach(var file in Files) {
				writer.Write(file.Path);
				writer.Write(file.Stamp);
				writer.Write(file.IsDeclaration);
				writer.Write(file.Edits.Count);
				foreach(var edit in file.Edits) {
					writer.Write(edit.Start);
					writer.Write(edit.Old);
					writer.Write(edit.New);
				}
			}
			writer.Write(Mentions.Count);
			foreach(var mention in Mentions) {
				writer.Write(mention.Path);
				writer.Write(mention.Stamp);
				writer.Write(mention.Start);
				writer.Write(mention.Old);
				writer.Write(mention.New);
				writer.Write((int)mention.Kind);
			}
			CodeProject.WriteList(writer, NewErrors);
			writer.Write(ViewModel);
			CodeProject.WriteList(writer, Missing);
			writer.Write(Handlers.Count);
			foreach(var handler in Handlers) {
				writer.Write(handler.Name);
				writer.Write(handler.Path);
				writer.Write(handler.Line);
				writer.Write(handler.IsNew);
			}
			writer.Write(Usages.Count);
			foreach(var usage in Usages) {
				writer.Write(usage.Path);
				writer.Write(usage.Text);
				writer.Write(usage.Line);
			}
			writer.Flush();
		}

		public static CodeRenameResult Read(BinaryReader reader)
		{
			var result = new CodeRenameResult { Problem = reader.ReadString() };
			for(int i = reader.ReadInt32(); i > 0; i--) {
				var file = new CodeFileEdits { Path = reader.ReadString(), Stamp = reader.ReadString(), IsDeclaration = reader.ReadBoolean() };
				for(int j = reader.ReadInt32(); j > 0; j--)
					file.Edits.Add(new CodeEdit { Start = reader.ReadInt32(), Old = reader.ReadString(), New = reader.ReadString() });
				result.Files.Add(file);
			}
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Mentions.Add(new CodeMention { Path = reader.ReadString(), Stamp = reader.ReadString(), Start = reader.ReadInt32(), Old = reader.ReadString(), New = reader.ReadString(), Kind = (MentionKind)reader.ReadInt32() });
			result.NewErrors = CodeProject.ReadList(reader);
			result.ViewModel = reader.ReadString();
			result.Missing = CodeProject.ReadList(reader);
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Handlers.Add(new HandlerPlace { Name = reader.ReadString(), Path = reader.ReadString(), Line = reader.ReadInt32(), IsNew = reader.ReadBoolean() });
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Usages.Add(new CodeUsage { Path = reader.ReadString(), Text = reader.ReadString(), Line = reader.ReadInt32() });
			return result;
		}
	}

	/// <summary>
	/// Asks the compiler in a separate process, stetic-rename. It takes hundreds of megabytes for a big solution, so it lives only as long as one question.
	/// </summary>
	public sealed class CodeRenamer
	{
		private readonly string executable;
		private readonly int timeout;

		public CodeRenamer(string executable, int timeoutMilliseconds = 300000)
		{
			this.executable = executable;
			timeout = timeoutMilliseconds;
		}

		/// <summary>Throws EditException if the code could not be read by the compiler.</summary>
		public async Task<CodeRenameResult> FindAsync(CodeRenameRequest request, CancellationToken cancel = default)
		{
			if(!File.Exists(executable))
				throw new EditException("The program that renames in the code was not found: " + executable);
			using(var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true }))
			using(var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
				stop.CancelAfter(timeout);
				var errors = new StringBuilder();
				process.ErrorDataReceived += (s, e) => {
					lock(errors)
						errors.AppendLine(e.Data);
				};
				process.BeginErrorReadLine();
				using(stop.Token.Register(() => Kill(process))) {
					try {
						return await Task.Run(() => {
							request.Write(new BinaryWriter(process.StandardInput.BaseStream));
							return CodeRenameResult.Read(new BinaryReader(process.StandardOutput.BaseStream));
						});
					} catch(Exception ex) when(ex is IOException || ex is ObjectDisposedException) {
						cancel.ThrowIfCancellationRequested();
						if(stop.IsCancellationRequested)
							throw new EditException("The code was not read in the allotted time");
						process.WaitForExit(2000);
						lock(errors)
							throw new EditException("The code could not be read: " + (errors.ToString().Trim().Split('\n')[0].Trim() is string first && first.Length > 0 ? first : ex.Message));
					} finally {
						Kill(process);
					}
				}
			}
		}

		private static void Kill(Process process)
		{
			try {
				if(!process.HasExited)
					process.Kill();
			} catch(Exception ex) when(ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) {
				// It has just exited
			}
		}
	}
}

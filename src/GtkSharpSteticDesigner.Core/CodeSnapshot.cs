using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The code generated for a view with certain libraries.</summary>
	public sealed class SnapshotEntry
	{
		private readonly byte[] code;

		public SnapshotEntry(string markup, string code, string problem)
		{
			Markup = MarkupKey(markup);
			this.code = Pack(code ?? "");
			Problem = problem ?? "";
		}

		public string Markup { get; }
		public string Code => Unpack(code);
		/// <summary>Why the code cannot be generated, empty if it can.</summary>
		public string Problem { get; }

		public bool IsSameAs(SnapshotEntry other) => Problem == other.Problem && code.SequenceEqual(other.code);
		public static string MarkupKey(string markup) => markup.Length + " " + markup.GetHashCode();

		public static SnapshotEntry Create(SteticView view, TypeCatalog types)
		{
			string markup = view.Element.OuterXml;
			try {
				return new SnapshotEntry(markup, ViewCodeGenerator.Generate(view.Element, types).Code, null);
			} catch(GenerationException ex) {
				return new SnapshotEntry(markup, null, ex.Message);
			}
		}

		/// <summary>There are hundreds of views, and their code is needed only if a library changes.</summary>
		private static byte[] Pack(string text)
		{
			using(var result = new MemoryStream()) {
				using(var stream = new DeflateStream(result, CompressionLevel.Fastest)) {
					var bytes = Encoding.UTF8.GetBytes(text);
					stream.Write(bytes, 0, bytes.Length);
				}
				return result.ToArray();
			}
		}

		private static string Unpack(byte[] bytes)
		{
			using(var reader = new StreamReader(new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress), Encoding.UTF8))
				return reader.ReadToEnd();
		}
	}

	/// <summary>What a new version of the libraries means for a view.</summary>
	public sealed class LibraryImpact
	{
		private LibraryImpact() { }

		public bool IsCodeChanged { get; private set; }
		public string Text { get; private set; }
		public IReadOnlyList<string> Differences { get; private set; } = new string[0];

		/// <summary>Null if the view is not affected.</summary>
		public static LibraryImpact Between(SnapshotEntry before, SnapshotEntry after)
		{
			if(before.IsSameAs(after))
				return null;
			if(after.Problem.Length > 0)
				return after.Problem == before.Problem ? null : new LibraryImpact { Text = after.Problem };
			if(before.Problem.Length > 0)
				return new LibraryImpact { IsCodeChanged = true, Text = "the code can be generated again" };
			var differences = CodeComparer.Differences(before.Code, after.Code);
			if(differences.Count == 0)
				return null;
			// A property that no longer exists silently disappears from the code, so it is named
			string Target(string line) => Regex.Match(line.Substring(1), @"^(?:this\.)?(\w+\.\w+)=").Groups[1].Value;
			var written = new HashSet<string>(differences.Where(d => d.StartsWith("+")).Select(Target));
			var lost = differences.Where(d => d.StartsWith("-")).Select(Target).Where(t => t.Length > 0 && !written.Contains(t)).Distinct().ToList();
			return new LibraryImpact {
				IsCodeChanged = true, Differences = differences,
				Text = lost.Count > 0 ? "no longer sets " + string.Join(", ", lost) : "differences in the code: " + differences.Count
			};
		}
	}
}

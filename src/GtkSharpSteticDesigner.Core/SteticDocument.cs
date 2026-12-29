using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>A single top-level view inside gui.stetic.</summary>
	public sealed class SteticView
	{
		internal int Start;
		internal int Length;
		/// <summary>The number of the first line in the file, 0 until it is counted.</summary>
		internal int FirstLine;
		private string saved;

		internal SteticView(XmlElement element)
		{
			Element = element;
			saved = element.OuterXml;
		}

		public XmlElement Element { get; private set; }
		/// <summary>The markup as it is stored on disk.</summary>
		public string SavedMarkup => saved;
		public string Id => Element.GetAttribute("id");
		public bool IsModified => Element.OuterXml != saved;

		/// <summary>Replaces the whole markup of the view. Earlier references to its elements become invalid.</summary>
		public void Replace(string markup)
		{
			var source = new XmlDocument { PreserveWhitespace = true };
			source.LoadXml(markup);
			var element = (XmlElement)Element.OwnerDocument.ImportNode(source.DocumentElement, true);
			Element.ParentNode.ReplaceChild(element, Element);
			Element = element;
		}

		/// <summary>The saved markup in a document of its own, with everything of gui.stetic that the code of a view depends on.</summary>
		public XmlElement SavedElement()
		{
			var document = new XmlDocument { PreserveWhitespace = true };
			var root = document.AppendChild(document.CreateElement(Element.OwnerDocument.DocumentElement.Name));
			foreach(var part in Element.OwnerDocument.DocumentElement.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "configuration" || e.LocalName == "action-group"))
				root.AppendChild(document.ImportNode(part, true));
			var source = new XmlDocument { PreserveWhitespace = true };
			source.LoadXml(saved);
			return (XmlElement)root.AppendChild(document.ImportNode(source.DocumentElement, true));
		}

		internal void MarkSaved() => saved = Element.OuterXml;
	}

	/// <summary>
	/// The whole gui.stetic. On saving, only the changed views are replaced,
	/// the rest of the file text is carried over unchanged.
	/// </summary>
	public sealed class SteticDocument
	{
		private readonly bool hasBom;
		private readonly string newLine;
		private string text;
		private readonly List<SteticView> views = new List<SteticView>();

		private SteticDocument(string text, bool hasBom)
		{
			this.text = text;
			this.hasBom = hasBom;
			newLine = text.Contains("\r\n") ? "\r\n" : "\n";
			Xml = new XmlDocument { PreserveWhitespace = true };
			Xml.LoadXml(text);
			if(Xml.DocumentElement.LocalName != "stetic-interface")
				throw new InvalidDataException("This is not a Stetic file: the root element is " + Xml.DocumentElement.LocalName);
			var ranges = FindViewRanges(text);
			var elements = Children(Xml.DocumentElement, "widget").ToList();
			if(ranges.Count != elements.Count)
				throw new InvalidDataException("Could not find the boundaries of the views in the Stetic file");
			for(int i = 0; i < elements.Count; i++)
				views.Add(new SteticView(elements[i]) { Start = ranges[i].Item1, Length = ranges[i].Item2 });
		}

		public XmlDocument Xml { get; }
		public IReadOnlyList<SteticView> Views => views;
		public bool IsModified => views.Any(v => v.IsModified);

		public static SteticDocument Load(string path) => Parse(File.ReadAllBytes(path));

		public static SteticDocument Parse(byte[] bytes)
		{
			bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
			var encoding = new UTF8Encoding(false, true);
			return new SteticDocument(bom ? encoding.GetString(bytes, 3, bytes.Length - 3) : encoding.GetString(bytes), bom);
		}

		public static SteticDocument Parse(string xml) => new SteticDocument(xml, false);

		/// <summary>The number of the line of the file on disk where the view begins, from 1.</summary>
		public int FirstLineOf(SteticView view)
		{
			if(view.FirstLine == 0) {
				view.FirstLine = 1;
				for(int i = 0; i < view.Start; i++)
					if(text[i] == '\n')
						view.FirstLine++;
			}
			return view.FirstLine;
		}

		/// <summary>Groups of actions shared by the views of the project. Each has its own class.</summary>
		public IEnumerable<XmlElement> SharedGroups => Children(Xml.DocumentElement, "action-group");

		public SteticView FindView(string id) => views.FirstOrDefault(v => v.Id == id);

		/// <summary>
		/// Transfers unsaved edits to a newer version of the file.
		/// Returns the views changed both here and there: they keep the version from disk.
		/// </summary>
		public IReadOnlyList<string> TransferChangesTo(SteticDocument fresh)
		{
			var conflicts = new List<string>();
			foreach(var view in views.Where(v => v.IsModified)) {
				var other = fresh.FindView(view.Id);
				if(other != null && other.SavedMarkup == view.SavedMarkup)
					other.Replace(view.Element.OuterXml);
				else if(other == null || other.SavedMarkup != view.Element.OuterXml)
					conflicts.Add(view.Id);
			}
			return conflicts;
		}

		/// <summary>The contents of the file without unsaved edits.</summary>
		public byte[] SavedBytes()
		{
			var body = new UTF8Encoding(false).GetBytes(text);
			return hasBom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
		}

		/// <summary>The file on disk with one more view at its end, where MonoDevelop puts new ones. The rest of the text stays as it is.</summary>
		public byte[] SavedBytesWith(string markup)
		{
			markup = ("  " + markup).Replace("\r\n", "\n").Replace("\n", newLine);
			string result;
			int end = views.Count > 0 ? views.Max(v => v.Start + v.Length) : text.LastIndexOf("</stetic-interface", StringComparison.Ordinal);
			if(views.Count > 0)
				result = text.Insert(end, newLine + markup);
			else if(end >= 0)
				result = text.Insert(end, (end > 0 && text[end - 1] == '\n' ? "" : newLine) + markup + newLine);
			else
				result = text.Substring(0, text.LastIndexOf("/>", StringComparison.Ordinal)).TrimEnd() + ">" + newLine + markup + newLine + "</stetic-interface>" + newLine;
			var body = new UTF8Encoding(false).GetBytes(result);
			return hasBom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
		}

		/// <summary>The contents of the file with the unsaved edits of all views, or of one of them.</summary>
		public byte[] ToBytes(string only = null)
		{
			var body = new UTF8Encoding(false).GetBytes(BuildText(false, only));
			return hasBom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
		}

		/// <summary>Lists one more control library in the header of the file.</summary>
		public void AddLibrary(string name)
		{
			var import = Children(Xml.DocumentElement, "import").FirstOrDefault();
			int end = text.IndexOf("</import>", StringComparison.Ordinal);
			if(import == null || end < 0 || views.Count > 0 && end > views[0].Start)
				return;
			int lineStart = text.LastIndexOf('\n', end) + 1;
			var library = Markup.New(import, "widget-library", "name", name);
			string line = text.Substring(lineStart, end - lineStart) + "  " + library.OuterXml + newLine;
			text = text.Insert(lineStart, line);
			foreach(var view in views)
				view.Start += line.Length;
			Markup.Insert(import, library, null);
		}

		/// <summary>Writes the edits of all views, or of one of them. Then the edits of the others stay unsaved.</summary>
		public void Save(string path, string only = null)
		{
			SafeFile.Write(path, ToBytes(only));
			text = BuildText(true, only);
		}

		private string BuildText(bool commit, string only)
		{
			var result = new StringBuilder(text.Length);
			int position = 0;
			foreach(var view in views) {
				result.Append(text, position, view.Start - position);
				int start = result.Length;
				bool isWritten = only == null || view.Id == only;
				if(isWritten && view.IsModified)
					result.Append(view.Element.OuterXml.Replace("\r\n", "\n").Replace("\n", newLine));
				else
					result.Append(text, view.Start, view.Length);
				position = view.Start + view.Length;
				if(commit) {
					view.Start = start;
					view.FirstLine = 0;
					view.Length = result.Length - start;
					if(isWritten)
						view.MarkSaved();
				}
			}
			result.Append(text, position, text.Length - position);
			return result.ToString();
		}

		/// <summary>The replacements in the text of the file that give a view another name: in the view itself and where other views contain it.</summary>
		internal static List<CodeEdit> RenameView(string text, bool hasView, string id, string name)
		{
			var result = new List<CodeEdit>();
			string visible = Regex.Replace(text, "<!--.*?-->", m => new string(' ', m.Length), RegexOptions.Singleline);
			foreach(Match tag in Regex.Matches(visible, @"<widget\s(?:[^>""']|""[^""]*""|'[^']*')*>"))
				foreach(Match attribute in Regex.Matches(tag.Value, @"\s(class|id)\s*=\s*(?:""([^""]*)""|'([^']*)')")) {
					var value = attribute.Groups[2].Success ? attribute.Groups[2] : attribute.Groups[3];
					if(value.Value == id && (attribute.Groups[1].Value == "class" || hasView))
						result.Add(new CodeEdit { Start = tag.Index + value.Index, Old = id, New = name });
				}
			return result;
		}

		/// <summary>The replacement that takes a view out of the text of a gui.stetic file.</summary>
		internal static CodeEdit RemoveView(string text, string id)
		{
			foreach(var range in FindViewRanges(text)) {
				var tag = Regex.Match(text.Substring(range.Item1, range.Item2), @"^<widget\s(?:[^>""']|""[^""]*""|'[^']*')*>").Value;
				if(Regex.Match(tag, @"\sid\s*=\s*(?:""([^""]*)""|'([^']*)')").Result("$1$2") != id)
					continue;
				int start = range.Item1, end = range.Item1 + range.Item2;
				while(start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t'))
					start--;
				while(end < text.Length && (text[end] == '\r' || text[end] == '\n') && text[end - 1] != '\n')
					end++;
				return new CodeEdit { Start = start, Old = text.Substring(start, end - start), New = "" };
			}
			throw new EditException("The view is not found in the markup: " + id);
		}

		private static List<Tuple<int, int>> FindViewRanges(string text)
		{
			var lines = new List<int> { 0 };
			for(int i = 0; i < text.Length; i++) {
				if(text[i] == '\n' || text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))
					lines.Add(i + 1);
			}
			var result = new List<Tuple<int, int>>();
			using(var reader = new XmlTextReader(new StringReader(text)) { WhitespaceHandling = WhitespaceHandling.All, DtdProcessing = DtdProcessing.Prohibit }) {
				int start = -1;
				while(reader.Read()) {
					if(reader.Depth != 1 || reader.LocalName != "widget")
						continue;
					int position = lines[reader.LineNumber - 1] + reader.LinePosition - 1;
					if(reader.NodeType == XmlNodeType.Element) {
						start = position - 1;
						if(reader.IsEmptyElement) {
							// '>' is allowed inside an attribute value, so the boundary is searched with quotes in mind
							int end = position;
							char quote = '\0';
							for(; quote != '\0' || text[end] != '>'; end++) {
								if(quote == '\0' && (text[end] == '"' || text[end] == '\''))
									quote = text[end];
								else if(text[end] == quote)
									quote = '\0';
							}
							result.Add(Tuple.Create(start, end + 1 - start));
						}
					} else if(reader.NodeType == XmlNodeType.EndElement) {
						result.Add(Tuple.Create(start, text.IndexOf('>', position) + 1 - start));
					}
				}
			}
			return result;
		}

		internal static IEnumerable<XmlElement> Children(XmlElement parent, string name) =>
			parent.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name);
	}

	/// <summary>Writes through a temporary file next to the target, so that a failure does not leave half a file.</summary>
	public static class SafeFile
	{
		public static void Write(string path, byte[] content)
		{
			string temp = path + ".tmp" + Guid.NewGuid().ToString("N");
			try {
				File.WriteAllBytes(temp, content);
				if(File.Exists(path))
					File.Replace(temp, path, null);
				else
					File.Move(temp, path);
			} finally {
				if(File.Exists(temp))
					File.Delete(temp);
			}
		}
	}
}

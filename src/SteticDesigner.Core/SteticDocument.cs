using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace SteticDesigner.Core
{
	/// <summary>Один вид верхнего уровня внутри gui.stetic.</summary>
	public sealed class SteticView
	{
		internal int Start;
		internal int Length;
		private string saved;

		internal SteticView(XmlElement element)
		{
			Element = element;
			saved = element.OuterXml;
		}

		public XmlElement Element { get; private set; }
		/// <summary>Разметка в том виде, в каком она лежит на диске.</summary>
		public string SavedMarkup => saved;
		public string Id => Element.GetAttribute("id");
		public bool IsModified => Element.OuterXml != saved;

		/// <summary>Заменяет разметку вида целиком. Прежние ссылки на его элементы становятся недействительны.</summary>
		public void Replace(string markup)
		{
			var source = new XmlDocument { PreserveWhitespace = true };
			source.LoadXml(markup);
			var element = (XmlElement)Element.OwnerDocument.ImportNode(source.DocumentElement, true);
			Element.ParentNode.ReplaceChild(element, Element);
			Element = element;
		}

		internal void MarkSaved() => saved = Element.OuterXml;
	}

	/// <summary>
	/// gui.stetic целиком. При сохранении заменяются только изменённые виды,
	/// остальной текст файла переносится без изменений.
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
				throw new InvalidDataException("Это не файл Stetic: корневой элемент " + Xml.DocumentElement.LocalName);
			var ranges = FindViewRanges(text);
			var elements = Children(Xml.DocumentElement, "widget").ToList();
			if(ranges.Count != elements.Count)
				throw new InvalidDataException("Не удалось определить границы видов в файле Stetic");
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

		public SteticView FindView(string id) => views.FirstOrDefault(v => v.Id == id);

		/// <summary>
		/// Переносит несохранённые правки в более свежую версию файла.
		/// Возвращает виды, которые изменились и здесь, и там: они остаются в версии с диска.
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

		/// <summary>Содержимое файла без несохранённых правок.</summary>
		public byte[] SavedBytes()
		{
			var body = new UTF8Encoding(false).GetBytes(text);
			return hasBom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
		}

		public byte[] ToBytes()
		{
			var body = new UTF8Encoding(false).GetBytes(BuildText(false));
			return hasBom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
		}

		public void Save(string path)
		{
			SafeFile.Write(path, ToBytes());
			text = BuildText(true);
		}

		private string BuildText(bool commit)
		{
			var result = new StringBuilder(text.Length);
			int position = 0;
			foreach(var view in views) {
				result.Append(text, position, view.Start - position);
				int start = result.Length;
				if(view.IsModified)
					result.Append(view.Element.OuterXml.Replace("\r\n", "\n").Replace("\n", newLine));
				else
					result.Append(text, view.Start, view.Length);
				position = view.Start + view.Length;
				if(commit) {
					view.Start = start;
					view.Length = result.Length - start;
					view.MarkSaved();
				}
			}
			result.Append(text, position, text.Length - position);
			return result.ToString();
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
							// '>' внутри значения атрибута допустим, поэтому граница ищется с учётом кавычек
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

	/// <summary>Запись через временный файл рядом, чтобы сбой не оставил половину файла.</summary>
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

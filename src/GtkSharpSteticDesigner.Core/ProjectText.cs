using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Adds items to a csproj as text. The rest of the file is not touched, so the git history stays clean.</summary>
	public static class ProjectText
	{
		/// <summary>
		/// The project file with new items next to each other. Gets the existing items of this kind and returns the index of the one
		/// to put them after.
		/// </summary>
		public static byte[] WithItems(string projectFile, string kind, IReadOnlyCollection<string> includes, Func<IReadOnlyList<string>, int> placeAfter)
		{
			var bytes = File.ReadAllBytes(projectFile);
			bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
			string text = new UTF8Encoding(false, true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
			string line = text.Contains("\r\n") ? "\r\n" : "\n";
			var added = includes.Select(i => "<" + kind + " Include=\"" + SecurityElement.Escape(Escape(i)) + "\" />").ToList();
			// Items inside comments must not be found, and the positions must stay the same
			string visible = Regex.Replace(text, "<!--.*?-->", m => new string(' ', m.Length), RegexOptions.Singleline);
			var items = Regex.Matches(visible, @"(?<indent>[ \t]*)<" + kind + @"\s[^>]*?(?:/>|>.*?</" + kind + @"\s*>)", RegexOptions.Singleline).Cast<Match>().ToList();
			if(items.Count > 0) {
				var after = items[placeAfter(items.Select(i => IncludeOf(i.Value)).ToList())];
				text = text.Insert(after.Index + after.Length, string.Concat(added.Select(a => line + after.Groups["indent"].Value + a)));
			} else {
				int end = visible.LastIndexOf("</Project>", StringComparison.Ordinal);
				if(end < 0)
					throw new EditException("Could not find where to add " + string.Join(", ", includes) + " in " + projectFile);
				text = text.Insert(end, "  <ItemGroup>" + line + string.Concat(added.Select(a => "    " + a + line)) + "  </ItemGroup>" + line);
			}
			new XmlDocument().LoadXml(text);
			return new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
		}

		private static string IncludeOf(string item) =>
			Unescape(System.Net.WebUtility.HtmlDecode(Regex.Match(item, @"\sInclude\s*=\s*(?:""([^""]*)""|'([^']*)')").Result("$1$2"))).Replace('/', '\\');

		public static bool IsPattern(string include) => include.IndexOfAny("*?".ToCharArray()) >= 0;

		/// <summary>The files that a pattern of a csproj takes.</summary>
		public static Regex Pattern(string include) =>
			new Regex("^" + Regex.Escape(Unescape(include)).Replace(@"\*\*\\", @"(?:.*\\)?").Replace(@"\*", @"[^\\]*").Replace(@"\?", @"[^\\]") + "$", RegexOptions.IgnoreCase);

		/// <summary>The replacements that a project file needs when its files get new names. The names are full paths.</summary>
		public static List<CodeEdit> RenameItems(string text, IReadOnlyDictionary<string, string> renamed, string projectFolder)
		{
			var result = new List<CodeEdit>();
			if(renamed.Count == 0)
				return result;
			string Find(string item) => !IsPattern(item) && !item.Contains("$(") && !item.Contains("@(") && renamed.TryGetValue(Path.GetFullPath(Path.Combine(projectFolder, item)), out var name) ? name : null;
			string FindNear(string item) => renamed.Where(r => Path.GetFileName(r.Key).Equals(Path.GetFileName(item), StringComparison.OrdinalIgnoreCase)).Select(r => r.Value).FirstOrDefault();
			string visible = Regex.Replace(text, "<!--.*?-->", m => new string(' ', m.Length), RegexOptions.Singleline);
			void Replace(Group place, Func<string, string> find)
			{
				int start = place.Index;
				foreach(var part in place.Value.Split(';')) {
					string old = part.Trim();
					if(old.Length > 0 && find(Unescape(System.Net.WebUtility.HtmlDecode(old)).Replace('/', '\\')) is string name) {
						// Only the name of the file changes, the folder stays as it is written
						int folder = old.LastIndexOfAny(new[] { '\\', '/' }) + 1;
						result.Add(new CodeEdit { Start = start + part.IndexOf(old, StringComparison.Ordinal) + folder, Old = old.Substring(folder), New = SecurityElement.Escape(Escape(Path.GetFileName(name))) });
					}
					start += part.Length + 1;
				}
			}
			foreach(Match match in Regex.Matches(visible, @"\s(?:Include|Update|Remove|Exclude)\s*=\s*(?:""([^""]*)""|'([^']*)')"))
				Replace(match.Groups[1].Success ? match.Groups[1] : match.Groups[2], Find);
			foreach(Match match in Regex.Matches(visible, @"\s(?:DependentUpon|Link)\s*=\s*""([^""]*)""|<(?:DependentUpon|Link)\s*>([^<]*)</"))
				Replace(match.Groups[1].Success ? match.Groups[1] : match.Groups[2], FindNear);
			return result.OrderBy(e => e.Start).ToList();
		}

		public static string FolderOf(string include)
		{
			int end = include.LastIndexOf('\\');
			return end < 0 ? "" : include.Substring(0, end);
		}

		/// <summary>What MSBuild and the IDE make of a folder name in a resource name or a namespace.</summary>
		public static string NamespaceOf(string folder) => string.Join(".", folder.Split('.').Select(Identifier));

		private static string Identifier(string name)
		{
			if(name.Length == 0)
				return name;
			string result = Regex.Replace(name, @"[^\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Cf}\p{Pc}]", "_");
			if(!Regex.IsMatch(name, @"^[\p{L}\p{Nl}\p{Pc}]") && result[0] != '_')
				result = "_" + result;
			return result == "_" ? "__" : result;
		}

		public static string Escape(string text) => Regex.Replace(text, @"[%$@;'()*?]", m => "%" + ((int)m.Value[0]).ToString("x2"));
		public static string Unescape(string text) => Regex.Replace(text, "%([0-9a-fA-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
	}
}

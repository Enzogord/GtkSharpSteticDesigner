using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// Compares code by meaning. Indentation, comments, spelling and wrapping of strings,
	/// the global:: prefix and the numbers of the wN local variables are ignored.
	/// </summary>
	public static class CodeComparer
	{
		public static bool AreEquivalent(string left, string right) => Normalize(left).SequenceEqual(Normalize(right));

		/// <summary>Statements present in only one of the versions: "-" in the first, "+" in the second.</summary>
		public static IReadOnlyList<string> Differences(string left, string right)
		{
			var numberedLeft = Normalize(left);
			var numberedRight = Normalize(right);
			var a = WithoutNumbers(numberedLeft);
			var b = WithoutNumbers(numberedRight);
			var result = new List<string>();
			var rest = b.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
			foreach(var line in a) {
				if(rest.TryGetValue(line, out int count) && count > 0)
					rest[line] = count - 1;
				else
					result.Add("-" + line);
			}
			foreach(var line in b.Distinct())
				result.AddRange(Enumerable.Repeat("+" + line, rest[line]));
			if(result.Count == 0 && !numberedLeft.SequenceEqual(numberedRight))
				result.Add("~statement order or another variable: " + a.Where((s, i) => numberedLeft[i] != numberedRight[i]).First());
			return result;
		}

		/// <summary>The same statements as in Differences, in the order of the code. The old and the new value of one property stand together.</summary>
		public static IReadOnlyList<DiffLine> Ordered(string left, string right)
		{
			var rest = Differences(left, right).GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count());
			string Key(string line) => WithoutNumbers(new[] { line })[0];
			var changes = new List<Change>();
			int block = 0;
			foreach(var line in Compare(left, right, Key)) {
				if(line.Change == LineChange.Same) {
					block++;
					continue;
				}
				string sign = line.Change == LineChange.Added ? "+" : "-";
				// A statement that has only moved is not a difference
				if(!rest.TryGetValue(sign + Key(line.Text), out int count) || count == 0)
					continue;
				rest[sign + Key(line.Text)] = count - 1;
				changes.Add(new Change { Line = line, Target = target.Match(line.Text).Groups[1].Value, Block = block });
			}

			// A property may be set in another place now. The names of local variables mean nothing outside of their place
			var removed = changes.Where(c => !c.IsAdded && c.Target.Length > 0 && c.Target[0] != '$').GroupBy(c => c.Target).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
			foreach(var added in changes.Where(c => c.IsAdded))
				if(removed.TryGetValue(added.Target, out var old))
					added.Block = old.Block;

			var result = new List<DiffLine>();
			foreach(var group in changes.GroupBy(c => c.Block).OrderBy(g => g.Key)) {
				var items = group.Where(c => !c.IsAdded).ToList();
				var paired = new HashSet<Change>();
				Change previous = null;
				foreach(var added in group.Where(c => c.IsAdded)) {
					var after = items.FirstOrDefault(c => !c.IsAdded && c.Target == added.Target && paired.Add(c)) ?? items.LastOrDefault(c => c.Element == added.Element) ?? previous;
					items.Insert(after == null ? items.Count : items.IndexOf(after) + 1, added);
					previous = added;
				}
				foreach(var item in items)
					item.Line.Text = WithNames(item.Line.Text);
				result.AddRange(items.Select(c => c.Line));
			}
			return result;
		}

		/// <summary>What a statement sets, calls or declares.</summary>
		private static readonly Regex target = new Regex(@"^(?:this\.)?(?:[\w.]+ )*([\w.$]+)(?=\+?=|\(|$)");

		private sealed class Change
		{
			public DiffLine Line;
			public string Target;
			public int Block;
			public bool IsAdded => Line.Change == LineChange.Added;
			public string Element => Target.Contains(".") ? Target.Substring(0, Target.LastIndexOf('.')) : Target;
		}

		/// <summary>Compares the statements in their order. The numbers are those of the code lines where the statements begin.</summary>
		private static IReadOnlyList<DiffLine> Compare(string left, string right, Func<string, string> key)
		{
			List<int> leftLines = new List<int>(), rightLines = new List<int>();
			var result = LineDiff.Compare(string.Join("\n", Normalize(left, leftLines)), string.Join("\n", Normalize(right, rightLines)), key);
			foreach(var line in result) {
				var numbers = line.Change == LineChange.Removed ? leftLines : rightLines;
				line.Number = numbers.Count == 0 ? 0 : numbers[line.Number - 1];
			}
			return result;
		}

		/// <summary>Gives the local variables names like in the generated code.</summary>
		private static string WithNames(string statement) => Regex.Replace(statement, @"\$(\d+)", "w$1");

		/// <summary>The statements that stand in another place or use another variable: "-" as in the first version, "+" as in the second, " " are their neighbours.</summary>
		public static IReadOnlyList<DiffLine> Moved(string left, string right)
		{
			var lines = Compare(left, right, null);
			foreach(var line in lines)
				line.Text = WithNames(line.Text);
			bool IsChanged(int i) => i >= 0 && i < lines.Count && lines[i].Change != LineChange.Same;
			// Without the lines around it a moved line looks the same in both places
			return lines.Where((l, i) => IsChanged(i - 1) || IsChanged(i) || IsChanged(i + 1)).ToList();
		}

		public static IReadOnlyList<string> Normalize(string code) => Normalize(code, new List<int>());

		/// <summary>Also fills the list with the number of the line where each statement begins.</summary>
		private static IReadOnlyList<string> Normalize(string code, List<int> lines)
		{
			int number = 1, counted = 0, begin = 0;
			var statements = new List<string>();
			var locals = new Dictionary<string, string>();
			var current = new StringBuilder();
			string pending = null;
			bool plus = false;

			void Flush()
			{
				if(pending != null)
					current.Append('"').Append(pending.Replace("\r\n", "\n").Replace("\n", "\\n")).Append('"');
				pending = null;
				if(plus)
					current.Append('+');
				plus = false;
			}

			void Literal(string value)
			{
				if(pending != null && plus) {
					pending += value;
					plus = false;
					return;
				}
				Flush();
				pending = value;
			}

			void End()
			{
				Flush();
				if(current.Length > 0) {
					statements.Add(current.ToString());
					lines.Add(begin);
				}
				current.Clear();
			}

			int i = 0;
			while(i < code.Length) {
				char c = code[i];
				for(; counted < i; counted++)
					if(code[counted] == '\n')
						number++;
				if(current.Length == 0 && pending == null)
					begin = number;
				if(char.IsWhiteSpace(c) || c == '\uFEFF') {
					i++;
				} else if(c == '/' && Next(code, i) == '/') {
					while(i < code.Length && code[i] != '\n')
						i++;
				} else if(c == '"') {
					Literal(ReadString(code, ref i, '"'));
				} else if(c == '@' && Next(code, i) == '"') {
					Literal(ReadVerbatim(code, ref i));
				} else if(c == '\'') {
					Flush();
					current.Append('\'').Append(ReadString(code, ref i, '\'')).Append('\'');
				} else if(char.IsLetter(c) || c == '_') {
					Flush();
					int start = i;
					while(i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] == '_'))
						i++;
					string word = code.Substring(start, i - start);
					if(word == "global" && string.CompareOrdinal(code, i, "::", 0, 2) == 0) {
						i += 2;
						continue;
					}
					if(word[0] == 'w' && word.Length > 1 && word.Skip(1).All(char.IsDigit)) {
						if(!locals.TryGetValue(word, out var renamed))
							locals[word] = renamed = "$" + (locals.Count + 1);
						word = renamed;
					}
					if(current.Length > 0 && (char.IsLetterOrDigit(current[current.Length - 1]) || current[current.Length - 1] == '_'))
						current.Append(' ');
					current.Append(word);
				} else if(c == '+' && pending != null && !plus && Next(code, i) != '=') {
					plus = true;
					i++;
				} else if(c == ';' || c == '{' || c == '}') {
					if(c != ';') {
						End();
						statements.Add(c.ToString());
						lines.Add(number);
					} else {
						End();
					}
					i++;
				} else {
					Flush();
					current.Append(c);
					i++;
				}
			}
			End();
			return RadioGroups(statements);
		}

		/// <summary>
		/// A radio group can be taken from any of its members, and Stetic picks one arbitrarily.
		/// Here it is always written through the first one.
		/// </summary>
		private static List<string> RadioGroups(List<string> statements)
		{
			const string suffix = ".Group";
			var first = new Dictionary<string, string>();
			return statements.Select(s => {
				int equals = s.IndexOf(suffix + "=", StringComparison.Ordinal);
				if(equals <= 0)
					return s;
				string member = s.Substring(0, equals);
				string value = s.Substring(equals + suffix.Length + 1);
				string owner = value.EndsWith(suffix) ? value.Substring(0, value.Length - suffix.Length) : null;
				if(owner == null || !first.TryGetValue(owner, out var root)) {
					first[member] = member;
					return s;
				}
				first[member] = root;
				return member + suffix + "=" + root + suffix;
			}).ToList();
		}

		/// <summary>Without variable numbers: an extra element must not drag every line after it into the list of differences.</summary>
		private static IReadOnlyList<string> WithoutNumbers(IEnumerable<string> statements) =>
			statements.Select(s => {
				var result = new StringBuilder();
				bool text = false;
				for(int i = 0; i < s.Length; i++) {
					if(s[i] == '"')
						text = !text;
					result.Append(s[i]);
					if(!text && s[i] == '$')
						while(i + 1 < s.Length && char.IsDigit(s[i + 1]))
							i++;
				}
				return result.ToString();
			}).ToList();

		private static char Next(string code, int i) => i + 1 < code.Length ? code[i + 1] : '\0';

		private static string ReadVerbatim(string code, ref int i)
		{
			var result = new StringBuilder();
			for(i += 2; i < code.Length; i++) {
				if(code[i] == '"') {
					if(Next(code, i) != '"')
						break;
					i++;
				}
				result.Append(code[i]);
			}
			i++;
			return result.ToString();
		}

		private static string ReadString(string code, ref int i, char quote)
		{
			var result = new StringBuilder();
			for(i++; i < code.Length && code[i] != quote; i++) {
				if(code[i] != '\\') {
					result.Append(code[i]);
					continue;
				}
				char c = code[++i];
				switch(c) {
					case 'n': result.Append('\n'); break;
					case 'r': result.Append('\r'); break;
					case 't': result.Append('\t'); break;
					case '0': result.Append('\0'); break;
					case 'u':
						result.Append((char)Convert.ToInt32(code.Substring(i + 1, 4), 16));
						i += 4;
						break;
					default: result.Append(c); break;
				}
			}
			i++;
			return result.ToString();
		}
	}
}

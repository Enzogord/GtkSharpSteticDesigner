using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Finds what the program loses when a code file is replaced: event handlers and elements that are not in the markup.</summary>
	public static class CodeLosses
	{
		private static readonly Regex handler = new Regex(@"^(?:this\.)?(.+?)\+=new .+\((?:this\.)?(\w+)\)$");
		private static readonly Regex field = new Regex(@"^(?:private|protected|public|internal) (\S+) (\w+)$");

		public static IReadOnlyList<string> Find(string before, string after) => Find(CodeComparer.Differences(before, after));

		public static IReadOnlyList<string> Find(IReadOnlyList<string> differences)
		{
			var fields = new HashSet<string>(Lines(differences, '+').Select(l => field.Match(l)).Where(m => m.Success).Select(m => m.Groups[2].Value));
			var result = new List<string>();
			foreach(var line in Lines(differences, '-')) {
				var match = handler.Match(line);
				if(match.Success)
					result.Add("Event handler: " + match.Groups[1].Value.Replace("$", "") + " no longer calls " + match.Groups[2].Value);
				match = field.Match(line);
				if(match.Success)
					result.Add("Element: " + match.Groups[2].Value + " (" + match.Groups[1].Value + ")" + (fields.Contains(match.Groups[2].Value) ? " changes its class" : " is not in the markup"));
			}
			return result;
		}

		private static IEnumerable<string> Lines(IEnumerable<string> differences, char sign) => differences.Where(d => d[0] == sign).Select(d => d.Substring(1));
	}
}

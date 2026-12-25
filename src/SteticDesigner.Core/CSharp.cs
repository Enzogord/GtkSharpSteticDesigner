using System;
using System.Globalization;
using System.Text;

namespace SteticDesigner.Core
{
	/// <summary>Запись значений так, как это делает CodeDom, которым пользовался Stetic.</summary>
	internal static class CSharp
	{
		private const int MaxLineLength = 80;

		public static string Global(string clrName) => "global::" + clrName.Replace('+', '.');

		public static string String(string value, string continuationIndent)
		{
			if(value.Length >= 256 && value.Length <= 1500 && value.IndexOf('\0') == -1)
				return "@\"" + value.Replace("\"", "\"\"") + "\"";
			var result = new StringBuilder("\"");
			for(int i = 0; i < value.Length; i++) {
				result.Append(Escape(value[i]));
				if(i > 0 && i % MaxLineLength == 0) {
					if(char.IsHighSurrogate(value[i]) && i < value.Length - 1 && char.IsLowSurrogate(value[i + 1]))
						result.Append(value[++i]);
					result.Append("\" +\n").Append(continuationIndent).Append('"');
				}
			}
			return result.Append('"').ToString();
		}

		private static string Escape(char c)
		{
			switch(c) {
				case '\r': return "\\r";
				case '\t': return "\\t";
				case '"': return "\\\"";
				case '\'': return "\\'";
				case '\\': return "\\\\";
				case '\0': return "\\0";
				case '\n': return "\\n";
				case '\u2028': return "\\u2028";
				case '\u2029': return "\\u2029";
				default: return c.ToString();
			}
		}

		public static string Char(string value) => "'" + (value == "\"" ? "\"" : Escape(value[0])) + "'";

		public static string Float(string value) => float.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture) + "F";

		public static string Double(string value) => double.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture) + "D";
	}
}

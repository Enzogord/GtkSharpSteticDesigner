using System;
using System.Collections.Generic;
using System.Linq;

namespace GtkSharpSteticDesigner.Core
{
	public enum LineChange { Same, Added, Removed }

	public sealed class DiffLine
	{
		public LineChange Change;
		public string Text;
		/// <summary>The number of the line, from 1: a removed line has its number in the old text, the other ones in the new text.</summary>
		public int Number;

		public override string ToString() => (Change == LineChange.Added ? "+" : Change == LineChange.Removed ? "-" : " ") + Text;
	}

	/// <summary>Compares two texts line by line, like git does.</summary>
	public static class LineDiff
	{
		/// <summary>With more changes than this the texts have little in common, and the whole middle part is shown as replaced.</summary>
		private const int MaxChanges = 1500;

		/// <summary>
		/// The lines of the new text together with the lines removed from the old one. In each place the removed lines come first.
		/// Lines with equal keys are the same, and the text of the new one is taken.
		/// </summary>
		public static IReadOnlyList<DiffLine> Compare(string oldText, string newText, Func<string, string> key = null)
		{
			string[] a = Lines(oldText), b = Lines(newText);
			var ids = new Dictionary<string, int>();
			int Id(string line)
			{
				line = key == null ? line : key(line);
				if(!ids.TryGetValue(line, out int id))
					ids[line] = id = ids.Count;
				return id;
			}
			int[] x = a.Select(Id).ToArray(), y = b.Select(Id).ToArray();
			bool[] removed = new bool[x.Length], added = new bool[y.Length];
			int start = 0, endX = x.Length, endY = y.Length;
			while(start < endX && start < endY && x[start] == y[start])
				start++;
			while(endX > start && endY > start && x[endX - 1] == y[endY - 1]) {
				endX--;
				endY--;
			}
			Mark(x, y, start, endX, endY, removed, added);
			Slide(b, y, added);
			Slide(a, x, removed);

			var result = new List<DiffLine>(b.Length + 16);
			for(int i = 0, j = 0; i < a.Length || j < b.Length;) {
				while(i < a.Length && removed[i])
					result.Add(new DiffLine { Change = LineChange.Removed, Text = a[i++], Number = i });
				while(j < b.Length && added[j])
					result.Add(new DiffLine { Change = LineChange.Added, Text = b[j++], Number = j });
				if(i < a.Length && !removed[i] && j < b.Length) {
					result.Add(new DiffLine { Text = b[j++], Number = j });
					i++;
				}
			}
			return result;
		}

		private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

		/// <summary>The algorithm of Myers: the shortest list of removed and added lines.</summary>
		private static void Mark(int[] x, int[] y, int start, int endX, int endY, bool[] removed, bool[] added)
		{
			int n = endX - start, m = endY - start, limit = Math.Min(n + m, MaxChanges);
			var steps = new List<int[]>();
			var furthest = new int[2 * limit + 3];
			int middle = limit + 1;
			for(int d = 0; d <= limit; d++) {
				for(int k = -d; k <= d; k += 2) {
					int i = k == -d || k != d && furthest[middle + k - 1] < furthest[middle + k + 1] ? furthest[middle + k + 1] : furthest[middle + k - 1] + 1;
					int j = i - k;
					while(i < n && j < m && i >= 0 && j >= 0 && x[start + i] == y[start + j]) {
						i++;
						j++;
					}
					furthest[middle + k] = i;
					if(i >= n && j >= m) {
						Trace(steps, n, m, d, start, removed, added);
						return;
					}
				}
				var step = new int[2 * d + 1];
				Array.Copy(furthest, middle - d, step, 0, step.Length);
				steps.Add(step);
			}
			for(int i = start; i < endX; i++)
				removed[i] = true;
			for(int j = start; j < endY; j++)
				added[j] = true;
		}

		private static void Trace(List<int[]> steps, int i, int j, int changes, int start, bool[] removed, bool[] added)
		{
			for(int d = changes; d > 0; d--) {
				var before = steps[d - 1];
				int At(int diagonal) => before[diagonal + d - 1];
				int k = i - j;
				bool insert = k == -d || k != d && At2(k - 1) < At2(k + 1);
				int At2(int diagonal) => Math.Abs(diagonal) > d - 1 ? -1 : At(diagonal);
				int previous = insert ? k + 1 : k - 1;
				i = At(previous);
				j = i - previous;
				if(insert)
					added[start + j] = true;
				else
					removed[start + i] = true;
			}
		}

		/// <summary>
		/// A block of changed lines can often be moved up without changing its meaning. The best place starts with the least indented
		/// line that opens something, so an added element is marked from its first line to its last one.
		/// </summary>
		private static void Slide(string[] lines, int[] ids, bool[] changed)
		{
			int Cost(int line) {
				string text = lines[line], trimmed = text.TrimStart();
				return (text.Length - trimmed.Length) * 2 + (trimmed.StartsWith("</") || trimmed.StartsWith("}") ? 1 : 0) + (trimmed.Length == 0 ? 1000 : 0);
			}
			for(int from = 0; from < changed.Length; from++) {
				if(!changed[from])
					continue;
				int to = from;
				while(to + 1 < changed.Length && changed[to + 1])
					to++;
				int best = 0;
				for(int shift = 1; from - shift >= 0 && !changed[from - shift] && ids[from - shift] == ids[to - shift + 1]; shift++)
					if(Cost(from - shift) < Cost(from - best))
						best = shift;
				for(int i = 0; i < best; i++) {
					changed[from - 1 - i] = true;
					changed[to - i] = false;
				}
				from = to;
			}
		}
	}
}

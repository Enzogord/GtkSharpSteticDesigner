using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// Which element of the edited markup had which name in the saved one. The names in the code written by hand are changed on saving, so undo has to
	/// take the renames back too: they are remembered for each state of the markup.
	/// </summary>
	internal sealed class NameHistory
	{
		private sealed class Trace
		{
			/// <summary>The name before the first rename. States without the trace are older and have this name.</summary>
			public string First;
			public bool IsHandler;
		}

		private readonly Dictionary<string, Dictionary<Trace, string>> states = new Dictionary<string, Dictionary<Trace, string>>();
		private Dictionary<Trace, string> current = new Dictionary<Trace, string>();
		private Dictionary<Trace, string> saved = new Dictionary<Trace, string>();

		public NameHistory(string markup) => Remember(markup);

		public void Rename(string old, string name, bool isHandler)
		{
			var trace = current.Where(c => c.Value == old && c.Key.IsHandler == isHandler).Select(c => c.Key).FirstOrDefault() ?? new Trace { First = old, IsHandler = isHandler };
			current = new Dictionary<Trace, string>(current) { [trace] = name };
		}

		public void Remember(string markup)
		{
			// Without new names there is nothing to keep, a state that is not known has none
			if(current.Count == 0)
				states.Remove(markup);
			else
				states[markup] = current;
		}

		/// <summary>Forgets the states that the history of edits cannot return to any more.</summary>
		public void Keep(IEnumerable<string> markups)
		{
			var kept = new HashSet<string>(markups);
			foreach(var markup in states.Keys.Where(m => !kept.Contains(m)).ToList())
				states.Remove(markup);
		}

		/// <summary>The markup is again what it was in one of the previous states.</summary>
		public void Return(string markup) => current = states.TryGetValue(markup, out var names) ? names : new Dictionary<Trace, string>();

		public void MarkSaved(string markup)
		{
			saved = current;
			Remember(markup);
		}

		/// <summary>The names in the saved markup and the present names of the same elements.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> Find(string savedMarkup, string markup)
		{
			var before = Names(savedMarkup);
			var now = Names(markup);
			var result = new List<KeyValuePair<string, string>>();
			foreach(var trace in saved.Keys.Union(current.Keys)) {
				string old = saved.TryGetValue(trace, out var o) ? o : trace.First, name = current.TryGetValue(trace, out var n) ? n : trace.First;
				if(old != name && before[trace.IsHandler].Contains(old) && now[trace.IsHandler].Contains(name) && result.All(r => r.Key != old && r.Value != name))
					result.Add(new KeyValuePair<string, string>(old, name));
			}
			return result;
		}

		private static ILookup<bool, string> Names(string markup)
		{
			var document = new XmlDocument();
			document.LoadXml(markup);
			return ViewEditor.Handlers(document.DocumentElement).Select(h => Tuple.Create(true, h))
				.Concat(document.SelectNodes("//widget/@id | //action/@id").OfType<XmlAttribute>().Select(a => Tuple.Create(false, a.Value))).ToLookup(n => n.Item1, n => n.Item2);
		}
	}

	public sealed partial class ViewEditor
	{
		internal static IEnumerable<string> Handlers(XmlElement root) => root.SelectNodes("descendant-or-self::*/signal/@handler").OfType<XmlAttribute>().Select(a => a.Value);

		/// <summary>The names of elements and event handlers that saving has to change in the code written by hand: the saved ones and the present ones.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> RenamedMembers => names.Find(view.SavedMarkup, Root.OuterXml);

		/// <summary>The markup has just been written.</summary>
		public void MarkSaved() => names.MarkSaved(Root.OuterXml);
	}
}

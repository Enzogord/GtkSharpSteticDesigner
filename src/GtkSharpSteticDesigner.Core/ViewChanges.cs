using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	public enum ElementChange { Added, Changed }

	/// <summary>What differs between two versions of the markup of a view, element by element.</summary>
	public sealed class ViewChanges
	{
		public static readonly ViewChanges None = new ViewChanges();

		public Dictionary<string, ElementChange> Elements { get; } = new Dictionary<string, ElementChange>();
		public List<string> Removed { get; } = new List<string>();

		private sealed class Entry
		{
			public string Parent, Own;
			public List<string> Children = new List<string>();
		}

		/// <summary>Elements are matched by name, so a renamed one is removed and added. Without the earlier version everything is added.</summary>
		public static ViewChanges Compare(string before, XmlElement after)
		{
			var result = new ViewChanges();
			var old = new Dictionary<string, Entry>();
			if(!string.IsNullOrWhiteSpace(before)) {
				var document = new XmlDocument();
				document.LoadXml(before);
				Read(document.DocumentElement, null, "", old);
			}
			var now = new Dictionary<string, Entry>();
			Read(after, null, "", now);
			foreach(var pair in now) {
				if(!old.TryGetValue(pair.Key, out var earlier))
					result.Elements[pair.Key] = ElementChange.Added;
				else if(earlier.Own != pair.Value.Own || earlier.Parent != pair.Value.Parent)
					result.Elements[pair.Key] = ElementChange.Changed;
			}
			// Positions shift when a neighbour is added, so only a new order of the elements that stayed is a change
			foreach(var pair in now.Where(p => old.ContainsKey(p.Key))) {
				var kept = pair.Value.Children.Where(c => old[pair.Key].Children.Contains(c)).ToList();
				var earlier = old[pair.Key].Children.Where(kept.Contains).ToList();
				for(int i = 0; i < kept.Count; i++)
					if(kept[i] != earlier[i])
						result.Elements[kept[i]] = ElementChange.Changed;
			}
			result.Removed.AddRange(old.Keys.Where(k => !now.ContainsKey(k)));
			return result;
		}

		private static void Read(XmlElement widget, string parent, string packing, Dictionary<string, Entry> entries)
		{
			var own = new StringBuilder(widget.Class()).Append(packing);
			foreach(var element in widget.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName != "child"))
				Append(own, element);
			var entry = entries[widget.Id()] = new Entry { Parent = parent };
			var children = new List<Tuple<int, string>>();
			foreach(var child in widget.Elements("child")) {
				var inner = child["widget"];
				if(inner == null)
					continue;
				var placing = new StringBuilder(child.GetAttribute("internal-child"));
				int position = children.Count;
				foreach(var property in child["packing"]?.Elements("property") ?? Enumerable.Empty<XmlElement>())
					if(property.GetAttribute("name") == "Position")
						int.TryParse(property.InnerText, out position);
					else
						Append(placing, property);
				children.Add(Tuple.Create(position, inner.Id()));
				Read(inner, widget.Id(), placing.ToString(), entries);
			}
			entry.Children = children.OrderBy(c => c.Item1).Select(c => c.Item2).ToList();
			entry.Own = own.ToString();
		}

		private static void Append(StringBuilder text, XmlElement element)
		{
			text.Append('<').Append(element.LocalName);
			foreach(var attribute in element.Attributes.Cast<XmlAttribute>().OrderBy(a => a.Name, StringComparer.Ordinal))
				text.Append(' ').Append(attribute.Name).Append('=').Append(attribute.Value);
			text.Append('>');
			var inner = element.ChildNodes.OfType<XmlElement>().ToList();
			if(inner.Count == 0)
				text.Append(element.InnerText);
			foreach(var child in inner)
				Append(text, child);
			text.Append("</>");
		}
	}
}

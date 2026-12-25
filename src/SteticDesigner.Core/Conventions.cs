using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace SteticDesigner.Core
{
	/// <summary>
	/// Stetic habits learned from the existing markup: property order, usual values
	/// and packing. They make an edit look as if MonoDevelop had made it.
	/// </summary>
	public sealed class Conventions
	{
		private readonly Dictionary<Tuple<string, string>, int> order = new Dictionary<Tuple<string, string>, int>();
		private readonly Dictionary<string, int> translated = new Dictionary<string, int>();
		private readonly Dictionary<string, List<XmlElement>> samples = new Dictionary<string, List<XmlElement>>();
		private readonly ConcurrentDictionary<string, object> cache = new ConcurrentDictionary<string, object>();
		private readonly TypeCatalog catalog;

		public Conventions(SteticDocument document, TypeCatalog catalog)
		{
			this.catalog = catalog;
			foreach(var widget in document.Views.SelectMany(v => Markup.Widgets((XmlElement)v.Element.CloneNode(true)))) {
				if(!samples.TryGetValue(widget.Class(), out var list))
					samples[widget.Class()] = list = new List<XmlElement>();
				list.Add(widget);
				Learn(widget);
				if((widget.ParentNode as XmlElement)?["packing"] is XmlElement packing)
					Learn(packing);
			}
		}

		private void Learn(XmlElement owner)
		{
			var names = owner.Elements("property").Select(p => p.GetAttribute("name")).ToList();
			for(int i = 0; i < names.Count; i++)
				for(int j = i + 1; j < names.Count; j++)
					Add(order, Tuple.Create(names[i], names[j]), 1);
			foreach(var property in owner.Elements("property"))
				Add(translated, property.GetAttribute("name"), property.GetAttribute("translatable") == "yes" ? 1 : -1);
		}

		private static void Add<T>(Dictionary<T, int> counts, T key, int value)
		{
			counts.TryGetValue(key, out int old);
			counts[key] = old + value;
		}

		private T Cached<T>(string key, Func<T> compute) => (T)cache.GetOrAdd(key, k => compute());

		public IEnumerable<KeyValuePair<string, int>> Classes => samples.Select(s => new KeyValuePair<string, int>(s.Key, s.Value.Count));

		public bool HasChildren(string type) => samples.TryGetValue(type, out var list) && list.Any(w => w.Elements("child").Any());

		/// <summary>Properties that have already been set on controls of this class.</summary>
		public ISet<string> UsedProperties(string type) =>
			Cached("used|" + type, () => new HashSet<string>(Samples(type).SelectMany(w => w.Elements("property")).Select(p => p.GetAttribute("name"))));

		public ISet<string> UsedEvents(string type) =>
			Cached("events|" + type, () => new HashSet<string>(Samples(type).SelectMany(w => w.Elements("signal")).Select(p => p.GetAttribute("name"))));

		private IEnumerable<XmlElement> Samples(string type)
		{
			if(samples.TryGetValue(type, out var own) && own.Count >= 3)
				return own;
			string gtk = catalog.GtkBase(type);
			return samples.Where(s => s.Key == type || gtk != null && catalog.GtkBase(s.Key) == gtk).SelectMany(s => s.Value);
		}

		public bool IsTranslatable(string property)
		{
			if(translated.TryGetValue(property, out int count) && count != 0)
				return count > 0;
			return property == "Label" || property == "LabelProp" || property == "Title" || property == "Items";
		}

		/// <summary>The place of a new property: after those Stetic usually writes before it.</summary>
		public XmlElement PropertyBefore(XmlElement owner, string name)
		{
			var existing = owner.Elements("property").ToList();
			int Count(string first, string second) => order.TryGetValue(Tuple.Create(first, second), out int n) ? n : 0;
			// A share, not a count: frequent properties must not outweigh rare ones
			double Wrong(string first, string second)
			{
				int right = Count(first, second), wrong = Count(second, first);
				return right + wrong == 0 ? 0 : (double)wrong / (right + wrong);
			}
			int best = existing.Count;
			double bestScore = double.MaxValue;
			for(int place = existing.Count; place >= 0; place--) {
				double score = existing.Select((p, i) => i < place ? Wrong(p.GetAttribute("name"), name) : Wrong(name, p.GetAttribute("name"))).Sum();
				if(score < bestScore - 1e-9) {
					best = place;
					bestScore = score;
				}
			}
			return best < existing.Count ? existing[best] : null;
		}

		/// <summary>Values that almost all controls of this class have.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> UsualProperties(string type) => Cached("properties|" + type, () => FindUsualProperties(type));

		private IReadOnlyList<KeyValuePair<string, string>> FindUsualProperties(string type)
		{
			var list = Samples(type).ToList();
			if(list.Count < 3)
				return new KeyValuePair<string, string>[0];
			return list.SelectMany(w => w.Elements("property")).GroupBy(p => new KeyValuePair<string, string>(p.GetAttribute("name"), p.InnerText))
				.Where(g => g.Count() >= list.Count * 0.8).Select(g => g.Key).ToList();
		}

		/// <summary>The most frequent packing of such a control in such a container, without coordinates.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> UsualPacking(string type, string container) => Cached("packing|" + type + "|" + container, () => FindUsualPacking(type, container));

		private IReadOnlyList<KeyValuePair<string, string>> FindUsualPacking(string type, string container)
		{
			string parentGtk = catalog.GtkBase(container);
			return Samples(type).Select(w => w.ParentNode as XmlElement)
				.Where(c => c?["packing"]?.Value("AutoSize") == "True" && c.ParentNode is XmlElement parent && catalog.GtkBase(parent.Class()) == parentGtk)
				.Select(c => c["packing"].Elements("property").Where(p => !IsCoordinate(p.GetAttribute("name"))).Select(p => new KeyValuePair<string, string>(p.GetAttribute("name"), p.InnerText)).ToList())
				.GroupBy(p => string.Join(";", p)).OrderByDescending(g => g.Count()).FirstOrDefault()?.First();
		}

		internal static bool IsCoordinate(string name) => name == "Position" || name.EndsWith("Attach") || name == "PackType" || name == "Padding" || name == "X" || name == "Y";
	}
}

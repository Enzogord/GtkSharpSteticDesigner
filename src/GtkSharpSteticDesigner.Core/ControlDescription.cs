using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>What the original designer knows about a class of GTK. The file with the descriptions is made of its answers by the tests of conformance.</summary>
	public sealed class ControlDescription
	{
		public sealed class Property
		{
			public string Name, Type;
			public bool IsTranslatable;
			/// <summary>The value that is not written to the markup, null if there is none.</summary>
			public string Default;
			/// <summary>The value that is written when the property is reset, null if the property just disappears.</summary>
			public string Reset;
			internal int Index;

			/// <summary>Numbers in the form in which Stetic writes them.</summary>
			public string Normalize(string value)
			{
				var culture = CultureInfo.InvariantCulture;
				switch(Type) {
					case "System.Int32":
					case "System.UInt32":
						return long.TryParse(value, NumberStyles.Integer, culture, out long whole) ? whole.ToString(culture) : value;
					case "System.Double":
						return double.TryParse(value, NumberStyles.Float, culture, out double number) ? number.ToString(culture) : value;
					case "System.Single":
						return float.TryParse(value, NumberStyles.Float, culture, out float small) ? small.ToString(culture) : value;
					default:
						return value;
				}
			}
		}

		/// <summary>What a control of a library takes from this class.</summary>
		public sealed class LibraryVariant
		{
			private readonly XmlElement sample;

			internal LibraryVariant(XmlElement xml)
			{
				Stretch = xml.GetAttribute("stretch");
				StretchInTable = xml.HasAttribute("table") ? xml.GetAttribute("table") : Stretch;
				sample = xml["widget"];
			}

			public string Stretch { get; }
			public string StretchInTable { get; }
			public XmlElement NewControl(XmlElement near) => (XmlElement)near.OwnerDocument.ImportNode(sample, true);
		}

		private static readonly Lazy<Dictionary<string, ControlDescription>> all = new Lazy<Dictionary<string, ControlDescription>>(Load);
		private readonly Dictionary<string, Property> properties;
		private readonly XmlElement sample;
		private readonly LibraryVariant open, closed;

		private ControlDescription(XmlElement xml)
		{
			Name = xml.GetAttribute("name");
			Stretch = xml.GetAttribute("stretch");
			StretchInTable = xml.HasAttribute("table") ? xml.GetAttribute("table") : Stretch;
			open = xml["open"] == null ? null : new LibraryVariant(xml["open"]);
			closed = xml["closed"] == null ? null : new LibraryVariant(xml["closed"]);
			properties = xml.Elements("property").Select((p, i) => new Property {
				Name = p.GetAttribute("name"), Type = p.GetAttribute("type"), IsTranslatable = p.HasAttribute("translatable"), Default = p.HasAttribute("default") ? p.GetAttribute("default") : null,
				Reset = p.HasAttribute("reset") ? p.GetAttribute("reset") : null, Index = i
			}).ToDictionary(p => p.Name);
			sample = xml["new"]?["widget"];
		}

		public string Name { get; }
		/// <summary>The directions in which a new control takes the free space: "H", "V", "HV" or nothing.</summary>
		public string Stretch { get; }
		/// <summary>The same in a cell of a table and in nested containers. Only an empty menu bar has a difference.</summary>
		public string StretchInTable { get; }
		public bool HasSample => sample != null;

		private static Dictionary<string, ControlDescription> Load()
		{
			var document = new XmlDocument();
			using(var stream = typeof(ControlDescription).Assembly.GetManifestResourceStream("Controls"))
				document.Load(stream);
			return document.DocumentElement.Elements("control").Select(c => new ControlDescription(c)).ToDictionary(c => c.Name);
		}

		public static ControlDescription Find(string name) => name != null && all.Value.TryGetValue(name, out var result) ? result : null;

		/// <summary>The description of the class or of its nearest base class.</summary>
		public static ControlDescription For(string type, TypeCatalog catalog) =>
			Find(type) ?? catalog.Chain(type).Select(t => Find(t.Name)).FirstOrDefault(d => d != null);

		/// <summary>What a control of a library made from this class looks like, null if it is not known.</summary>
		public LibraryVariant InLibrary(LibraryControl control) => control.AllowsChildren ? open : closed;

		public Property FindProperty(string name) => properties.TryGetValue(name, out var result) ? result : null;

		/// <summary>The markup of a new control together with its contents.</summary>
		public XmlElement NewControl(XmlElement near) => (XmlElement)near.OwnerDocument.ImportNode(sample, true);

		/// <summary>The element before which a new property has to be written, null for the end.</summary>
		public XmlElement PropertyBefore(XmlElement owner, string name)
		{
			int index = FindProperty(name).Index;
			return owner.Elements("property").FirstOrDefault(p => FindProperty(p.GetAttribute("name")) is Property other ? other.Index > index : true);
		}
	}
}

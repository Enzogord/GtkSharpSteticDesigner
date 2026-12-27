using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GtkSharpSteticDesigner.Core
{
	public sealed class CatalogProperty
	{
		public string Name;
		public string Type;
		public bool CanWrite;
	}

	/// <summary>What a control library tells Stetic about its control.</summary>
	public sealed class LibraryControl
	{
		public sealed class Property
		{
			public string Name;
			public bool IsTranslatable;
		}

		/// <summary>The class whose behaviour and properties the control takes.</summary>
		public string Base;
		public bool AllowsChildren;
		/// <summary>Own properties in the order in which Stetic writes them.</summary>
		public readonly List<Property> Properties = new List<Property>();
	}

	/// <summary>What the generator needs to know about a type. Does not depend on a loaded GTK.</summary>
	public sealed class CatalogType
	{
		public string Name;
		public string Base;
		public bool IsEnum;
		/// <summary>Values of the enum are combined with each other.</summary>
		public bool IsFlags;
		/// <summary>The object can be created with new T().</summary>
		public bool HasDefaultConstructor;
		/// <summary>The class of packing properties, for example Gtk.Box+BoxChild.</summary>
		public string PackingType;
		/// <summary>The palette group from the Category attribute of the class itself.</summary>
		public string Category;
		/// <summary>Null for the controls of GTK and for the classes that Stetic does not offer.</summary>
		public LibraryControl Library;
		public readonly Dictionary<string, CatalogProperty> Properties = new Dictionary<string, CatalogProperty>();
		/// <summary>Event name and handler type in C# notation.</summary>
		public readonly Dictionary<string, string> Events = new Dictionary<string, string>();
		/// <summary>The type of the second argument of an event handler. Missing for plain System.EventArgs.</summary>
		public readonly Dictionary<string, string> EventArgs = new Dictionary<string, string>();
		public readonly Dictionary<string, long> EnumValues = new Dictionary<string, long>();
	}

	public abstract class TypeCatalog
	{
		private readonly Dictionary<string, CatalogType> types = new Dictionary<string, CatalogType>();

		protected abstract CatalogType Load(string name);

		/// <summary>The icon of a class for the palette, null if the library does not provide one.</summary>
		public virtual byte[] Icon(string name) => null;

		/// <summary>The controls of the libraries that can be added to a view, also those that the project does not use yet.</summary>
		public virtual IReadOnlyList<string> PaletteTypes => new string[0];

		/// <summary>The file of the library that has the control, null for GTK and for unknown classes.</summary>
		public virtual string LibraryFile(string type) => null;

		/// <summary>The markup a library was built with, null if the library does not contain it.</summary>
		public virtual SteticDocument BuiltMarkup(string assembly) => null;

		/// <summary>How the project wants its code to be generated.</summary>
		public DesignSettings Settings { get; set; } = DesignSettings.Default;

		/// <summary>New names of classes and the names they had before. The built libraries still have the previous ones.</summary>
		public IReadOnlyDictionary<string, string> Renamed { get; set; }

		/// <summary>The name a renamed class has in the built libraries.</summary>
		protected string BuiltName(string name, Func<string, bool> exists)
		{
			string found = name;
			for(int i = 0; i < 50 && Renamed != null && !exists(found) && Renamed.TryGetValue(found, out var before); i++)
				found = before;
			return found;
		}

		public CatalogType Find(string name)
		{
			if(name == null)
				return null;
			lock(types) {
				if(types.TryGetValue(name, out var type) && (type != null || Renamed == null || !Renamed.ContainsKey(name)))
					return type;
				type = Load(name);
				if(type == null && BuiltName(name, n => Load(n) != null) is string before && before != name && Load(before) is CatalogType built) {
					built.Name = name;
					type = built;
				}
				return types[name] = type;
			}
		}

		public IEnumerable<CatalogType> Chain(string name)
		{
			for(var type = Find(name); type != null; type = Find(type.Base))
				yield return type;
		}

		public bool Is(string name, string baseName) => Chain(name).Any(t => t.Name == baseName);

		public CatalogProperty FindProperty(string type, string property) =>
			Chain(type).Select(t => t.Properties.TryGetValue(property, out var p) ? p : null).FirstOrDefault(p => p != null);

		/// <summary>The class of GTK from which Stetic makes a control of a library, null for other classes.</summary>
		public string LibraryBase(string type)
		{
			string name = type;
			for(int i = 0; i < 50 && Find(name)?.Library is LibraryControl library; i++)
				name = library.Base;
			return name != type && name != null && name.StartsWith("Gtk.") ? name : null;
		}

		/// <summary>The properties that a control has besides those of GTK, in the order of the markup.</summary>
		public IReadOnlyList<LibraryControl.Property> LibraryProperties(string type)
		{
			var levels = new List<IEnumerable<LibraryControl.Property>>();
			for(string name = type; levels.Count < 50 && Find(name)?.Library is LibraryControl library; name = library.Base)
				levels.Insert(0, library.Properties);
			return levels.SelectMany(l => l).GroupBy(p => p.Name).Select(g => g.First()).Where(p => FindProperty(type, p.Name)?.CanWrite == true).ToList();
		}

		/// <summary>
		/// The value that Stetic writes for a property of a library until it is changed. Null if nothing is written: for texts and objects,
		/// and for the types of the library itself, which Stetic does not know.
		/// </summary>
		public string InitialValue(string type, string property)
		{
			string name = FindProperty(type, property)?.Type;
			switch(name) {
				case "System.Boolean":
					return "False";
				case "System.Guid":
					return Guid.Empty.ToString();
				case "System.SByte": case "System.Byte": case "System.Int16": case "System.UInt16": case "System.Int32": case "System.UInt32": case "System.Int64": case "System.UInt64":
				case "System.Single": case "System.Double": case "System.Decimal": case "System.DateTime": case "System.TimeSpan":
					return "0";
			}
			if(name == null || !name.StartsWith("System.") && !new[] { "Gtk", "Gdk", "Pango", "Atk", "GLib" }.Contains(name.Substring(0, Math.Max(0, name.LastIndexOf('.')))) || Find(name)?.IsEnum != true)
				return null;
			return Find(name).EnumValues.Where(v => v.Value == 0).Select(v => v.Key).FirstOrDefault() ?? "0";
		}

		public string FindEvent(string type, string name) =>
			Chain(type).Select(t => t.Events.TryGetValue(name, out var e) ? e : null).FirstOrDefault(e => e != null);

		/// <summary>The class of the arguments that a handler of the event gets.</summary>
		public string FindEventArgs(string type, string name) =>
			Chain(type).FirstOrDefault(t => t.Events.ContainsKey(name)) is CatalogType owner && owner.EventArgs.TryGetValue(name, out var args) ? args : "System.EventArgs";

		public string FindPackingType(string type) => Chain(type).Select(t => t.PackingType).FirstOrDefault(p => p != null);

		/// <summary>The nearest base class from GTK#.</summary>
		public string GtkBase(string type) => Chain(type).Select(t => t.Name).FirstOrDefault(n => n.StartsWith("Gtk."));

		/// <summary>Saves all types read so far, so that the libraries are not needed later.</summary>
		public void WriteSnapshot(TextWriter writer)
		{
			foreach(var type in types.Values.Where(t => t != null).OrderBy(t => t.Name, StringComparer.Ordinal)) {
				writer.Write("T|{0}|{1}|{2}|{3}|{4}{5}\n", type.Name, type.Base, type.IsFlags ? 2 : type.IsEnum ? 1 : 0, type.HasDefaultConstructor ? 1 : 0, type.PackingType, type.Category == null ? "" : "|" + type.Category);
				if(type.Library != null) {
					writer.Write("L|{0}|{1}\n", type.Library.Base, type.Library.AllowsChildren ? 1 : 0);
					foreach(var p in type.Library.Properties)
						writer.Write("S|{0}|{1}\n", p.Name, p.IsTranslatable ? 1 : 0);
				}
				foreach(var p in type.Properties.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
					writer.Write("P|{0}|{1}|{2}\n", p.Name, p.Type, p.CanWrite ? 1 : 0);
				foreach(var e in type.Events.OrderBy(e => e.Key, StringComparer.Ordinal))
					writer.Write("E|{0}|{1}{2}\n", e.Key, e.Value, type.EventArgs.TryGetValue(e.Key, out var args) ? "|" + args : "");
				foreach(var v in type.EnumValues.OrderBy(v => v.Key, StringComparer.Ordinal))
					writer.Write("V|{0}|{1}\n", v.Key, v.Value.ToString(CultureInfo.InvariantCulture));
			}
		}
	}

	/// <summary>A catalog from a saved snapshot.</summary>
	public sealed class SnapshotTypeCatalog : TypeCatalog
	{
		private readonly Dictionary<string, CatalogType> all = new Dictionary<string, CatalogType>();

		public SnapshotTypeCatalog(TextReader reader)
		{
			CatalogType current = null;
			string line;
			while((line = reader.ReadLine()) != null) {
				var f = line.Split('|');
				string Text(int i) => f[i].Length == 0 ? null : f[i];
				switch(f[0]) {
					case "T":
						current = new CatalogType { Name = f[1], Base = Text(2), IsEnum = f[3] != "0", IsFlags = f[3] == "2", HasDefaultConstructor = f[4] == "1", PackingType = Text(5), Category = f.Length > 6 ? Text(6) : null };
						all[current.Name] = current;
						break;
					case "L":
						current.Library = new LibraryControl { Base = f[1], AllowsChildren = f[2] == "1" };
						break;
					case "S":
						current.Library.Properties.Add(new LibraryControl.Property { Name = f[1], IsTranslatable = f[2] == "1" });
						break;
					case "P":
						current.Properties[f[1]] = new CatalogProperty { Name = f[1], Type = f[2], CanWrite = f[3] == "1" };
						break;
					case "E":
						current.Events[f[1]] = f[2];
						if(f.Length > 3)
							current.EventArgs[f[1]] = f[3];
						break;
					case "V":
						current.EnumValues[f[1]] = long.Parse(f[2], CultureInfo.InvariantCulture);
						break;
				}
			}
		}

		protected override CatalogType Load(string name) => all.TryGetValue(name, out var type) ? type : null;

		public override IReadOnlyList<string> PaletteTypes => all.Values.Where(t => t.Library != null).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
	}
}

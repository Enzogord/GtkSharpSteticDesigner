using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SteticDesigner.Core
{
	public sealed class CatalogProperty
	{
		public string Name;
		public string Type;
		public bool CanWrite;
	}

	/// <summary>Сведения о типе, нужные генератору. Не зависят от загруженного GTK.</summary>
	public sealed class CatalogType
	{
		public string Name;
		public string Base;
		public bool IsEnum;
		/// <summary>Объект можно создать как new T().</summary>
		public bool HasDefaultConstructor;
		/// <summary>Класс свойств упаковки, например Gtk.Box+BoxChild.</summary>
		public string PackingType;
		/// <summary>Группа в палитре из атрибута Category самого класса.</summary>
		public string Category;
		public readonly Dictionary<string, CatalogProperty> Properties = new Dictionary<string, CatalogProperty>();
		/// <summary>Имя события и тип обработчика в записи C#.</summary>
		public readonly Dictionary<string, string> Events = new Dictionary<string, string>();
		public readonly Dictionary<string, long> EnumValues = new Dictionary<string, long>();
	}

	public abstract class TypeCatalog
	{
		private readonly Dictionary<string, CatalogType> types = new Dictionary<string, CatalogType>();

		protected abstract CatalogType Load(string name);

		/// <summary>Значок класса для палитры, null, если библиотека его не задаёт.</summary>
		public virtual byte[] Icon(string name) => null;

		public CatalogType Find(string name)
		{
			if(name == null)
				return null;
			lock(types) {
				if(!types.TryGetValue(name, out var type))
					types[name] = type = Load(name);
				return type;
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

		public string FindEvent(string type, string name) =>
			Chain(type).Select(t => t.Events.TryGetValue(name, out var e) ? e : null).FirstOrDefault(e => e != null);

		public string FindPackingType(string type) => Chain(type).Select(t => t.PackingType).FirstOrDefault(p => p != null);

		/// <summary>Ближайший базовый класс из GTK#.</summary>
		public string GtkBase(string type) => Chain(type).Select(t => t.Name).FirstOrDefault(n => n.StartsWith("Gtk."));

		/// <summary>Сохраняет все уже прочитанные типы, чтобы работать без библиотек.</summary>
		public void WriteSnapshot(TextWriter writer)
		{
			foreach(var type in types.Values.Where(t => t != null).OrderBy(t => t.Name, StringComparer.Ordinal)) {
				writer.Write("T|{0}|{1}|{2}|{3}|{4}{5}\n", type.Name, type.Base, type.IsEnum ? 1 : 0, type.HasDefaultConstructor ? 1 : 0, type.PackingType, type.Category == null ? "" : "|" + type.Category);
				foreach(var p in type.Properties.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
					writer.Write("P|{0}|{1}|{2}\n", p.Name, p.Type, p.CanWrite ? 1 : 0);
				foreach(var e in type.Events.OrderBy(e => e.Key, StringComparer.Ordinal))
					writer.Write("E|{0}|{1}\n", e.Key, e.Value);
				foreach(var v in type.EnumValues.OrderBy(v => v.Key, StringComparer.Ordinal))
					writer.Write("V|{0}|{1}\n", v.Key, v.Value.ToString(CultureInfo.InvariantCulture));
			}
		}
	}

	/// <summary>Каталог из сохранённого снимка.</summary>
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
						current = new CatalogType { Name = f[1], Base = Text(2), IsEnum = f[3] == "1", HasDefaultConstructor = f[4] == "1", PackingType = Text(5), Category = f.Length > 6 ? Text(6) : null };
						all[current.Name] = current;
						break;
					case "P":
						current.Properties[f[1]] = new CatalogProperty { Name = f[1], Type = f[2], CanWrite = f[3] == "1" };
						break;
					case "E":
						current.Events[f[1]] = f[2];
						break;
					case "V":
						current.EnumValues[f[1]] = long.Parse(f[2], CultureInfo.InvariantCulture);
						break;
				}
			}
		}

		protected override CatalogType Load(string name) => all.TryGetValue(name, out var type) ? type : null;
	}
}

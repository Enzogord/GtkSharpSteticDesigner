using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;

namespace SteticDesigner.Core
{
	/// <summary>
	/// A catalog that reads assembly metadata. No assembly code is executed,
	/// and the files are read into memory, so they are not locked.
	/// </summary>
	public sealed class AssemblyTypeCatalog : TypeCatalog, IDisposable
	{
		private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
		private readonly MetadataLoadContext context;
		private readonly List<Assembly> assemblies = new List<Assembly>();
		private readonly Resolver resolver;
		private readonly Dictionary<string, ToolboxEntry> toolbox = new Dictionary<string, ToolboxEntry>();
		private readonly Dictionary<string, byte[]> icons = new Dictionary<string, byte[]>();

		private sealed class ToolboxEntry
		{
			public Assembly Assembly;
			public string Category, Icon;
		}

		public AssemblyTypeCatalog(IEnumerable<string> gtkAssemblies, IEnumerable<string> libraries, IEnumerable<string> searchDirectories)
		{
			var gtk = gtkAssemblies.ToList();
			var libs = libraries.ToList();
			resolver = new Resolver(gtk.Concat(libs).Select(Path.GetDirectoryName).Concat(searchDirectories)
				.Concat(new[] { Framework, Path.Combine(Framework, "WPF") }).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
			context = new MetadataLoadContext(resolver, "mscorlib");
			foreach(var path in gtk.Concat(libs))
				assemblies.Add(resolver.LoadFile(context, path));
			foreach(var assembly in assemblies)
				ReadToolbox(assembly);
		}

		/// <summary>A control library can describe its controls for Stetic in an embedded objects.xml.</summary>
		private void ReadToolbox(Assembly assembly)
		{
			var bytes = Resource(assembly, "objects.xml");
			if(bytes == null)
				return;
			var xml = new XmlDocument();
			try {
				xml.Load(new MemoryStream(bytes));
			} catch(XmlException) {
				return;
			}
			foreach(var item in xml.GetElementsByTagName("object").OfType<XmlElement>())
				toolbox[item.GetAttribute("type")] = new ToolboxEntry { Assembly = assembly, Category = item.GetAttribute("palette-category"), Icon = item.GetAttribute("icon") };
		}

		public override SteticDocument BuiltMarkup(string name)
		{
			var assembly = assemblies.FirstOrDefault(a => a.GetName().Name.Equals(name, StringComparison.OrdinalIgnoreCase));
			string resource = assembly?.GetManifestResourceNames().FirstOrDefault(n => n == "gui.stetic" || n.EndsWith(".gui.stetic"));
			return resource == null ? null : SteticDocument.Parse(Resource(assembly, resource));
		}

		private static byte[] Resource(Assembly assembly, string name)
		{
			using(var stream = assembly.GetManifestResourceStream(name)) {
				if(stream == null)
					return null;
				var copy = new MemoryStream();
				stream.CopyTo(copy);
				return copy.ToArray();
			}
		}

		public override byte[] Icon(string name)
		{
			lock(icons) {
				if(!icons.TryGetValue(name, out var icon))
					icons[name] = icon = FindIcon(name);
				return icon;
			}
		}

		private byte[] FindIcon(string name)
		{
			if(toolbox.TryGetValue(name, out var entry))
				return entry.Icon.Length == 0 ? null : Resource(entry.Assembly, entry.Icon);
			if(!name.StartsWith("Gtk."))
				return null;
			// Stetic itself kept the icons of the standard controls. The wrapper library carries copies of them: yButton and Button look the same
			string plain = name.Substring(4);
			var wrapper = toolbox.FirstOrDefault(t => t.Key.EndsWith(".y" + plain)).Value;
			if(wrapper != null && wrapper.Icon.Length > 0)
				return Resource(wrapper.Assembly, wrapper.Icon);
			string file = plain.ToLowerInvariant() + ".png";
			return toolbox.Values.Select(t => t.Assembly).Distinct()
				.SelectMany(a => a.GetManifestResourceNames().Where(r => r == file || r.EndsWith(".icons." + file)).Select(r => Resource(a, r))).FirstOrDefault();
		}

		private static string Framework => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework\v4.0.30319");

		public void Dispose() => context.Dispose();

		protected override CatalogType Load(string name)
		{
			var type = assemblies.Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null) ?? resolver.FindLoaded(name);
			if(type == null)
				return null;
			var result = new CatalogType {
				Name = name,
				Base = type.BaseType?.FullName,
				IsEnum = type.IsEnum,
				Category = Category(type) ?? (toolbox.TryGetValue(name, out var entry) && entry.Category.Length > 0 ? entry.Category : null),
				PackingType = type.GetNestedTypes().Where(t => t.Name.EndsWith("Child") && InheritsPacking(t)).Select(t => t.FullName).FirstOrDefault()
			};
			if(type.IsEnum) {
				foreach(var field in type.GetFields(BindingFlags.Public | BindingFlags.Static)) {
					object raw = field.GetRawConstantValue();
					result.EnumValues[field.Name] = raw is ulong big ? unchecked((long)big) : Convert.ToInt64(raw);
				}
				return result;
			}
			result.HasDefaultConstructor = type.GetConstructors().Any(c => c.GetParameters().All(p => p.IsOptional));
			foreach(var property in type.GetProperties(Declared).Where(p => p.GetIndexParameters().Length == 0)) {
				string propertyType = TryName(() => property.PropertyType);
				if(propertyType != null && !result.Properties.ContainsKey(property.Name))
					result.Properties[property.Name] = new CatalogProperty { Name = property.Name, Type = propertyType, CanWrite = property.GetSetMethod() != null };
			}
			foreach(var item in type.GetEvents(Declared)) {
				try {
					result.Events[item.Name] = HandlerName(item.EventHandlerType);
				} catch(FileNotFoundException) {
					// The handler comes from an assembly that is not available, so the event cannot be used
				}
			}
			return result;
		}

		private static string Category(Type type)
		{
			try {
				return type.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.ComponentModel.CategoryAttribute" && a.ConstructorArguments.Count == 1)
					.Select(a => a.ConstructorArguments[0].Value as string).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();
			} catch(FileNotFoundException) {
				// The attributes come from an assembly that is not available
				return null;
			}
		}

		private static bool InheritsPacking(Type type)
		{
			for(; type != null; type = type.BaseType)
				if(type.FullName == "Gtk.Container+ContainerChild")
					return true;
			return false;
		}

		private static string TryName(Func<Type> get)
		{
			try {
				var type = get();
				return type.FullName ?? type.Name;
			} catch(FileNotFoundException) {
				return null;
			}
		}

		private static string HandlerName(Type type)
		{
			if(!type.IsGenericType)
				return type.FullName.Replace('+', '.');
			string name = Regex.Replace(type.GetGenericTypeDefinition().FullName, @"`\d+", "").Replace('+', '.');
			return name + "<" + string.Join(", ", type.GetGenericArguments().Select(HandlerName)) + ">";
		}

		private sealed class Resolver : MetadataAssemblyResolver
		{
			private readonly List<string> directories;
			private readonly Dictionary<string, Assembly> loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

			public Resolver(List<string> directories) => this.directories = directories;

			public Assembly LoadFile(MetadataLoadContext context, string path)
			{
				string name = Path.GetFileNameWithoutExtension(path);
				if(!loaded.TryGetValue(name, out var assembly))
					loaded[name] = assembly = context.LoadFromByteArray(File.ReadAllBytes(path));
				return assembly;
			}

			public Type FindLoaded(string name) => loaded.Values.ToList().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);

			public override Assembly Resolve(MetadataLoadContext context, AssemblyName name)
			{
				if(loaded.TryGetValue(name.Name, out var assembly))
					return assembly;
				var path = directories.SelectMany(d => new[] { ".dll", ".exe" }.Select(e => Path.Combine(d, name.Name + e))).FirstOrDefault(File.Exists);
				return path == null ? null : LoadFile(context, path);
			}
		}
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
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
		private readonly HashSet<Assembly> described = new HashSet<Assembly>();
		private readonly Dictionary<string, byte[]> icons = new Dictionary<string, byte[]>();

		private sealed class ToolboxEntry
		{
			public Assembly Assembly;
			public string Category, Icon;
			public LibraryControl Control;
			public bool IsInternal;
		}

		private readonly Dictionary<Assembly, string> libraryFiles = new Dictionary<Assembly, string>();
		private List<string> paletteTypes;

		public AssemblyTypeCatalog(IEnumerable<string> gtkAssemblies, IEnumerable<string> libraries, IEnumerable<string> searchDirectories)
		{
			var gtk = gtkAssemblies.ToList();
			var libs = libraries.ToList();
			resolver = new Resolver(gtk.Concat(libs).Select(Path.GetDirectoryName).Concat(searchDirectories)
				.Concat(new[] { Framework, Path.Combine(Framework, "WPF") }).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
			context = new MetadataLoadContext(resolver, "mscorlib");
			foreach(var path in gtk.Concat(libs))
				assemblies.Add(resolver.LoadFile(context, path));
			foreach(var path in libs)
				libraryFiles[resolver.LoadFile(context, path)] = path;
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
			described.Add(assembly);
			foreach(var item in xml.GetElementsByTagName("object").OfType<XmlElement>()) {
				string children = item.GetAttribute("allow-children");
				var control = item.GetAttribute("base-type").Length == 0 ? null : new LibraryControl { Base = item.GetAttribute("base-type"), AllowsChildren = children != "false" && children != "no" };
				control?.Properties.AddRange((item["itemgroups"]?.GetElementsByTagName("property").OfType<XmlElement>() ?? new XmlElement[0]).Select(p =>
					new LibraryControl.Property { Name = p.GetAttribute("name"), IsTranslatable = p.HasAttribute("translatable") }));
				toolbox[item.GetAttribute("type")] = new ToolboxEntry { Assembly = assembly, Category = item.GetAttribute("palette-category"), Icon = item.GetAttribute("icon"), Control = control, IsInternal = item.HasAttribute("internal") };
			}
		}

		public override string LibraryFile(string type)
		{
			var assembly = assemblies.FirstOrDefault(a => a.GetType(type, false) != null);
			return assembly != null && libraryFiles.TryGetValue(assembly, out var path) ? path : null;
		}

		/// <summary>What the descriptions of the libraries offer and the classes marked for the toolbox.</summary>
		public override IReadOnlyList<string> PaletteTypes
		{
			get {
				if(paletteTypes == null) {
					var names = toolbox.Where(t => t.Value.Category.Length > 0 && !t.Value.IsInternal && libraryFiles.ContainsKey(t.Value.Assembly)).Select(t => t.Key).ToList();
					foreach(var assembly in libraryFiles.Keys)
						names.AddRange(TypesOf(assembly).Where(t => IsOffered(t, described.Contains(assembly))).Select(t => t.FullName));
					paletteTypes = names.Distinct().Where(CanBeAdded).OrderBy(n => n, StringComparer.Ordinal).ToList();
				}
				return paletteTypes;
			}
		}

		private static IEnumerable<Type> TypesOf(Assembly assembly)
		{
			try {
				return assembly.GetTypes();
			} catch(ReflectionTypeLoadException e) {
				// Some classes need assemblies that are not available
				return e.Types.Where(t => t != null);
			}
		}

		private bool IsOffered(Type type, bool isDescribed)
		{
			try {
				if(!type.IsClass || !type.IsPublic || type.IsAbstract || type.IsGenericTypeDefinition)
					return false;
				bool isMarked = Attributes(type, "ToolboxItem").LastOrDefault()?.ConstructorArguments[0].Value is true;
				return isMarked || !isDescribed && Find(type.FullName)?.Library != null;
			} catch(FileNotFoundException) {
				return false;
			}
		}

		private bool CanBeAdded(string name)
		{
			try {
				return Find(name) is CatalogType type && type.HasDefaultConstructor && Is(name, "Gtk.Widget") && !Is(name, "Gtk.Window");
			} catch(FileNotFoundException) {
				return false;
			}
		}

		#region Libraries without a description

		private static readonly HashSet<string> editable = new HashSet<string>(("Boolean Char SByte Byte Int16 UInt16 Int32 UInt32 Int64 UInt64 Decimal Single Double DateTime String String[] TimeSpan").Split(' ').Select(t => "System." + t)) { "Gtk.Adjustment" };

		private static IEnumerable<CustomAttributeData> Attributes(MemberInfo member, string name) =>
			member.GetCustomAttributesData().Where(a => a.AttributeType.FullName == "System.ComponentModel." + name + "Attribute" && a.ConstructorArguments.Count > 0);

		private static bool Flag(MemberInfo member, string name, bool other) => Attributes(member, name).Select(a => a.ConstructorArguments[0].Value).OfType<bool>().DefaultIfEmpty(other).Last();

		private bool IsGtk(Assembly assembly) => assembly.GetName().Name.EndsWith("-sharp");

		/// <summary>The control as Stetic itself describes it by the attributes of the class. Null if the class is not meant for the palette.</summary>
		private LibraryControl Reflect(Type type)
		{
			if(IsGtk(type.Assembly) || described.Contains(type.Assembly) || type.IsAbstract || !type.IsClass || !assemblies.Contains(type.Assembly))
				return null;
			try {
				var mark = Attributes(type, "ToolboxItem").LastOrDefault()?.ConstructorArguments[0];
				if(mark != null && (mark.Value.Value == null || mark.Value.Value is false))
					return null;
				if(mark == null && (type.BaseType == null || type.BaseType.Assembly == type.Assembly || Find(type.BaseType.FullName)?.Library == null))
					return null;
				var control = new LibraryControl();
				var groups = new List<KeyValuePair<string, List<LibraryControl.Property>>>();
				for(var level = type; level != null; level = level.BaseType) {
					if(level != type && (IsGtk(level.Assembly) || Find(level.FullName)?.Library != null)) {
						control.Base = level.FullName;
						break;
					}
					foreach(var property in level.GetProperties(Declared).Where(p => p.GetGetMethod() != null && p.GetSetMethod() != null && p.GetIndexParameters().Length == 0 && editable.Contains(TryName(() => p.PropertyType) ?? ""))) {
						if(!Flag(property, "Browsable", true))
							continue;
						string category = Attributes(property, "Category").Select(a => a.ConstructorArguments[0].Value as string).LastOrDefault() ?? "";
						if(groups.All(g => g.Key != category))
							groups.Add(new KeyValuePair<string, List<LibraryControl.Property>>(category, new List<LibraryControl.Property>()));
						groups.First(g => g.Key == category).Value.Add(new LibraryControl.Property { Name = property.Name, IsTranslatable = Flag(property, "Localizable", false) });
					}
				}
				control.Properties.AddRange(groups.SelectMany(g => g.Value));
				return control.Base == null ? null : control;
			} catch(FileNotFoundException) {
				// The attributes or a base class come from an assembly that is not available
				return null;
			}
		}

		#endregion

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
					icons[name] = icon = FindIcon(BuiltName(name, toolbox.ContainsKey));
				return icon;
			}
		}

		private byte[] FindIcon(string name)
		{
			if(toolbox.TryGetValue(name, out var entry))
				return entry.Icon.Length == 0 ? null : Resource(entry.Assembly, entry.Icon);
			if(!name.StartsWith("Gtk."))
				return null;
			// Stetic itself kept the icons of the standard controls. The wrapper library carries copies of them: xButton and Button look the same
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
				IsFlags = type.IsEnum && type.GetCustomAttributesData().Any(a => a.AttributeType.Name == "FlagsAttribute"),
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
			result.Library = toolbox.TryGetValue(name, out entry) && entry.Assembly == type.Assembly ? entry.Control : Reflect(type);
			result.HasDefaultConstructor = type.GetConstructors().Any(c => c.GetParameters().All(p => p.IsOptional));
			foreach(var property in type.GetProperties(Declared).Where(p => p.GetIndexParameters().Length == 0)) {
				string propertyType = TryName(() => property.PropertyType);
				if(propertyType != null && !result.Properties.ContainsKey(property.Name))
					result.Properties[property.Name] = new CatalogProperty { Name = property.Name, Type = propertyType, CanWrite = property.GetSetMethod() != null };
			}
			foreach(var item in type.GetEvents(Declared)) {
				try {
					result.Events[item.Name] = HandlerName(item.EventHandlerType);
					var parameters = item.EventHandlerType.GetMethod("Invoke").GetParameters();
					if(parameters.Length == 2 && parameters[1].ParameterType.FullName is string args && args != "System.EventArgs")
						result.EventArgs[item.Name] = args;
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

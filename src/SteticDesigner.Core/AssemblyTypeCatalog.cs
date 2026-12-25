using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace SteticDesigner.Core
{
	/// <summary>
	/// Каталог, который читает метаданные сборок. Код сборок не выполняется,
	/// а файлы читаются в память и не блокируются.
	/// </summary>
	public sealed class AssemblyTypeCatalog : TypeCatalog, IDisposable
	{
		private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
		private readonly MetadataLoadContext context;
		private readonly List<Assembly> assemblies = new List<Assembly>();
		private readonly Resolver resolver;

		public AssemblyTypeCatalog(IEnumerable<string> gtkAssemblies, IEnumerable<string> libraries, IEnumerable<string> searchDirectories)
		{
			var gtk = gtkAssemblies.ToList();
			var libs = libraries.ToList();
			resolver = new Resolver(gtk.Concat(libs).Select(Path.GetDirectoryName).Concat(searchDirectories)
				.Concat(new[] { Framework, Path.Combine(Framework, "WPF") }).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
			context = new MetadataLoadContext(resolver, "mscorlib");
			foreach(var path in gtk.Concat(libs))
				assemblies.Add(resolver.LoadFile(context, path));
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
				Category = Category(type),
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
					// Обработчик из сборки, которой нет рядом: такое событие недоступно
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
				// Атрибуты из сборки, которой нет рядом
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>What the compiler gets from a csproj. MSBuild is not started, so nothing is written and unusual conditions are not evaluated.</summary>
	public sealed class CodeProject
	{
		private static readonly string[] skipped = { "bin", "obj", ".git", ".vs", "packages", "node_modules" };

		public CodeProject(string file)
		{
			File = Path.GetFullPath(file);
			string folder = Path.GetDirectoryName(File);
			var document = new XmlDocument();
			document.Load(File);
			var nodes = document.SelectNodes("//*").OfType<XmlElement>().ToList();
			string Value(string name) => nodes.FirstOrDefault(e => e.LocalName == name && !e.InnerText.Contains("$("))?.InnerText.Trim();
			bool IsOff(string name) => string.Equals(Value(name), "false", StringComparison.OrdinalIgnoreCase);
			AssemblyName = Value("AssemblyName") ?? Path.GetFileNameWithoutExtension(File);
			Framework = Regex.Match(Value("TargetFrameworkVersion") ?? Value("TargetFramework") ?? (Value("TargetFrameworks") ?? "").Split(';').FirstOrDefault(f => Regex.IsMatch(f, @"^net4\d+$")) ?? "", @"^(?:v|net)(4[\d.]*)$").Groups[1].Value;
			if(Framework.Length > 0 && !Framework.Contains("."))
				Framework = string.Join(".", Framework.ToCharArray());

			var symbols = new List<string> { "DEBUG", "TRACE" };
			foreach(var item in nodes.Where(e => e.LocalName == "DefineConstants" && IsUsual((XmlElement)e.ParentNode) && IsUsual(e)))
				symbols.AddRange(item.InnerText.Split(';', ',', ' ').Select(s => s.Trim()).Where(s => Regex.IsMatch(s, @"^\w+$")));
			Symbols = symbols.Distinct().ToList();

			string Full(string include) => Path.GetFullPath(Path.Combine(folder, ProjectText.Unescape(include)));
			IEnumerable<string> Parts(XmlElement item, string attribute) => item.GetAttribute(attribute).Split(';').Select(p => p.Trim().Replace('/', '\\')).Where(p => p.Length > 0 && !p.Contains("$(") && !p.Contains("@("));
			var items = nodes.Where(e => e.LocalName == "Compile").ToList();
			bool isSdk = document.DocumentElement.HasAttribute("Sdk") || nodes.Any(e => e.LocalName == "Sdk" || e.LocalName == "Import" && e.HasAttribute("Sdk"));
			Lazy<List<string>> all = new Lazy<List<string>>(() => FindFiles(folder).Select(f => f.Substring(folder.Length + 1)).ToList());
			var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if(isSdk && !IsOff("EnableDefaultItems") && !IsOff("EnableDefaultCompileItems"))
				found.UnionWith(all.Value);
			foreach(var item in items) {
				foreach(var part in Parts(item, "Include")) {
					if(!ProjectText.IsPattern(part))
						found.Add(ProjectText.Unescape(part));
					else
						found.UnionWith(all.Value.Where(f => ProjectText.Pattern(part).IsMatch(f)));
				}
				foreach(var part in Parts(item, "Remove"))
					found.RemoveWhere(f => ProjectText.IsPattern(part) ? ProjectText.Pattern(part).IsMatch(f) : f.Equals(ProjectText.Unescape(part), StringComparison.OrdinalIgnoreCase));
			}
			Files = found.Select(f => Path.GetFullPath(Path.Combine(folder, f))).Where(System.IO.File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			References = nodes.Where(e => e.LocalName == "ProjectReference").SelectMany(e => Parts(e, "Include")).Select(Full).ToList();
			Libraries = nodes.Where(e => e.LocalName == "HintPath" && !e.InnerText.Contains("$(")).Select(e => Full(e.InnerText.Trim())).Where(System.IO.File.Exists).ToList();
		}

		private CodeProject(BinaryReader reader)
		{
			File = reader.ReadString();
			AssemblyName = reader.ReadString();
			Framework = reader.ReadString();
			Symbols = ReadList(reader);
			Files = ReadList(reader);
			References = ReadList(reader);
			Libraries = ReadList(reader);
		}

		public string File { get; }
		public string AssemblyName { get; }
		/// <summary>The version of .NET Framework, for example 4.6.2, empty if it is something else.</summary>
		public string Framework { get; }
		public IReadOnlyList<string> Symbols { get; }
		/// <summary>Full paths of the source files that exist.</summary>
		public IReadOnlyList<string> Files { get; }
		/// <summary>Full paths of the referenced projects.</summary>
		public IReadOnlyList<string> References { get; }
		public IReadOnlyList<string> Libraries { get; }

		/// <summary>The settings of the Debug configuration are taken, others are skipped.</summary>
		private static bool IsUsual(XmlElement element) => !element.HasAttribute("Condition") || element.GetAttribute("Condition").IndexOf("Debug", StringComparison.OrdinalIgnoreCase) >= 0 && !element.GetAttribute("Condition").Contains("!=");

		private static IEnumerable<string> FindFiles(string folder) => Directory.GetFiles(folder, "*.cs")
			.Concat(Directory.GetDirectories(folder).Where(d => !skipped.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)).SelectMany(FindFiles));

		internal static void WriteList(BinaryWriter writer, IReadOnlyCollection<string> list)
		{
			writer.Write(list.Count);
			foreach(var item in list)
				writer.Write(item);
		}

		internal static List<string> ReadList(BinaryReader reader) => Enumerable.Range(0, reader.ReadInt32()).Select(i => reader.ReadString()).ToList();

		internal void Write(BinaryWriter writer)
		{
			writer.Write(File);
			writer.Write(AssemblyName);
			writer.Write(Framework);
			foreach(var list in new[] { Symbols, Files, References, Libraries })
				WriteList(writer, list);
		}

		internal static CodeProject Read(BinaryReader reader) => new CodeProject(reader);
	}
}

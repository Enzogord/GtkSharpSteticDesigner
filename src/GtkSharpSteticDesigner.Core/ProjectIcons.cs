using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>An icon the project registers under a name of its own. Widgets refer to it as "stock:name size".</summary>
	public sealed class ProjectIcon
	{
		public string Name { get; internal set; }
		/// <summary>The picture: "resource:..." or "stock:...".</summary>
		public string Image { get; internal set; }
	}

	/// <summary>
	/// The icon factory of gui.stetic. A change is written into the markup and generated.cs at once; the views are not touched.
	/// </summary>
	public static class ProjectIcons
	{
		public static IReadOnlyList<ProjectIcon> List(SteticDocument document) => Sets(document.Xml)
			.Select(s => new ProjectIcon { Name = s.GetAttribute("id"), Image = s.Elements("source").Select(x => x.Value("Image")).FirstOrDefault() ?? "" }).ToList();

		/// <summary>Views and shared groups of actions whose markup refers to the icon.</summary>
		public static IReadOnlyList<string> Users(SteticDocument document, string name)
		{
			bool Refers(XmlElement owner) => owner.SelectNodes("descendant::property").OfType<XmlElement>().Any(p => p.InnerText == "stock:" + name || p.InnerText.StartsWith("stock:" + name + " ", StringComparison.Ordinal));
			return document.Views.Where(v => Refers(v.Element)).Select(v => v.Id)
				.Concat(document.SharedGroups.Where(Refers).Select(g => "the shared group " + g.GetAttribute("name"))).ToList();
		}

		public static ChangeSet Add(string steticFile, string name, string image)
		{
			if(string.IsNullOrEmpty(image))
				throw new EditException("Choose a picture for the icon");
			return Change(steticFile, (document, factory) => {
				CheckName(factory, name);
				var set = Markup.New(factory, "icon-set", "id", name);
				Markup.Insert(factory, set, null);
				var source = Markup.New(set, "source");
				Markup.Insert(set, source, null);
				Markup.Insert(source, Markup.NewProperty(source, "Image", image), null);
			});
		}

		public static ChangeSet Rename(string steticFile, string name, string newName) => Change(steticFile, (document, factory) => {
			var set = Find(document, factory, name);
			CheckName(factory, newName);
			set.SetAttribute("id", newName);
		});

		public static ChangeSet Delete(string steticFile, string name) => Change(steticFile, (document, factory) => Markup.Remove(Find(document, factory, name)));

		private static IEnumerable<XmlElement> Sets(XmlDocument xml) => xml.DocumentElement.Elements("icon-factory").SelectMany(f => f.Elements("icon-set"));

		private static XmlElement Find(SteticDocument document, XmlElement factory, string name)
		{
			var set = factory.Elements("icon-set").FirstOrDefault(s => s.GetAttribute("id") == name) ?? throw new EditException("There is no icon " + name);
			var users = Users(document, name);
			if(users.Count > 0)
				throw new EditException("The icon " + name + " is used in " + string.Join(", ", users.Take(10)) + (users.Count > 10 ? " and " + (users.Count - 10) + " more" : "") + ". Choose another picture there first");
			return set;
		}

		private static void CheckName(XmlElement factory, string name)
		{
			if(!Regex.IsMatch(name ?? "", @"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$") || name.StartsWith("gtk-", StringComparison.Ordinal))
				throw new EditException("The name of an icon consists of Latin letters, digits, dots, dashes and underscores, and does not start with \"gtk-\"");
			if(factory.Elements("icon-set").Any(s => s.GetAttribute("id") == name))
				throw new EditException("There is already an icon " + name);
		}

		private static ChangeSet Change(string steticFile, Action<SteticDocument, XmlElement> edit)
		{
			var changes = new ChangeSet();
			var file = changes.File(steticFile);
			string text = file.OldText, newLine = text.Contains("\r\n") ? "\r\n" : "\n";
			var document = SteticDocument.Parse(text);
			var factory = document.Xml.DocumentElement.Elements("icon-factory").FirstOrDefault();
			// The factory has no namesakes deeper in the file: views hold only widgets, properties and actions
			var place = Regex.Match(text, @"<icon-factory\s*/>|<icon-factory[\s>][\s\S]*?</icon-factory>");
			if(factory != null != place.Success)
				throw new InvalidDataException("Could not find the icon factory in the Stetic file");
			if(factory == null)
				Markup.Insert(document.Xml.DocumentElement, factory = Markup.New(document.Xml.DocumentElement, "icon-factory"), document.Xml.DocumentElement.Elements("widget").FirstOrDefault());
			edit(document, factory);

			string markup = factory.OuterXml.Replace("\r\n", "\n").Replace("\n", newLine);
			var replaced = new CodeEdit { Start = place.Index, Old = place.Value, New = markup };
			if(!factory.Elements("icon-set").Any()) {
				// An empty factory is removed together with its line
				int start = place.Index, end = place.Index + place.Length;
				while(start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t'))
					start--;
				while(end < text.Length && (text[end] == '\r' || text[end] == '\n') && text[end - 1] != '\n')
					end++;
				replaced = new CodeEdit { Start = start, Old = text.Substring(start, end - start), New = "" };
			} else if(!place.Success) {
				// Stetic writes it after the list of libraries
				var import = Regex.Match(text, @"</import>[ \t]*\r?\n|<import\s*/>[ \t]*\r?\n");
				int at = import.Success ? import.Index + import.Length : text.LastIndexOf("</stetic-interface", StringComparison.Ordinal);
				if(at < 0)
					throw new InvalidDataException("Could not find where to put the icons in the Stetic file");
				replaced = new CodeEdit { Start = at, Old = "", New = "  " + markup + newLine };
			}
			file.Add(new[] { replaced });
			AddCode(changes, steticFile, text, file.NewText);
			return changes;
		}

		/// <summary>generated.cs creates the icons.</summary>
		private static void AddCode(ChangeSet changes, string steticFile, string oldMarkup, string newMarkup)
		{
			string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(steticFile)), SteticProject.SharedFile);
			if(!System.IO.File.Exists(path))
				return;
			var code = changes.File(path);
			var settings = DesignSettings.Read(steticFile);
			string generated = SharedCodeGenerator.Generate(SteticDocument.Parse(newMarkup), settings).Replace("\r\n", "\n");
			if(code.OldText.Contains("\r\n"))
				generated = generated.Replace("\n", "\r\n");
			if(generated == code.OldText)
				return;
			if(code.OldText.Replace("\r\n", "\n") != SharedCodeGenerator.Generate(SteticDocument.Parse(oldMarkup), settings).Replace("\r\n", "\n"))
				changes.Warnings.Add(SteticProject.SharedFile + " differs from the markup, it will be generated anew");
			code.Add(new[] { new CodeEdit { Start = 0, Old = code.OldText, New = generated } });
		}
	}
}

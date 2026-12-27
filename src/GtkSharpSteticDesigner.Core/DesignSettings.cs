using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The settings of code generation that MonoDevelop kept in the element GtkDesignInfo of the csproj.</summary>
	public sealed class DesignSettings
	{
		public bool Gettext { get; private set; } = true;
		/// <summary>The class whose GetString translates the strings marked for translation.</summary>
		public string GettextClass { get; private set; } = "Mono.Unix.Catalog";
		/// <summary>The class whose LoadFromResource loads the pictures of the project.</summary>
		public string ImageLoaderClass { get; private set; } = "Gdk.Pixbuf";

		public static DesignSettings Default { get; } = new DesignSettings();

		/// <summary>The settings of the project of the markup, the defaults if there is no project.</summary>
		public static DesignSettings Read(string steticFile)
		{
			string project = ProjectResources.FindProjectFile(steticFile);
			if(project == null)
				return Default;
			var document = new XmlDocument();
			document.Load(project);
			var info = document.SelectNodes("//*").OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "GtkDesignInfo");
			var settings = new DesignSettings();
			if(info == null)
				return settings;
			string Value(string name) => info.GetAttribute(name).Trim();
			settings.Gettext = !Value("generateGettext").Equals("false", StringComparison.OrdinalIgnoreCase);
			string Class(string name, string other)
			{
				string value = Value(name);
				if(value.Length == 0)
					return other;
				if(!Regex.IsMatch(value, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$"))
					throw new InvalidDataException("GtkDesignInfo of " + project + ": " + name + " is not the name of a class: " + value);
				return value;
			}
			settings.GettextClass = Class("gettextClass", settings.GettextClass);
			settings.ImageLoaderClass = Class("imageResourceLoaderClass", settings.ImageLoaderClass);
			return settings;
		}
	}
}

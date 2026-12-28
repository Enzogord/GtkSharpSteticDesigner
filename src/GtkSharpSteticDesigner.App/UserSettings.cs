using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml;
using System.Xml.Linq;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>A solution or a project in the list of the start page.</summary>
	public sealed class RecentProject
	{
		public RecentProject(string path)
		{
			Path = path;
			// gui.stetic of a project is in its gtk-gui folder, the name of the project folder says more
			var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
			foreach(var common in new[] { "gui.stetic", "gtk-gui" }) {
				if(parts.Count > 1 && parts.Last().Equals(common, StringComparison.OrdinalIgnoreCase))
					parts.RemoveAt(parts.Count - 1);
			}
			Name = parts.LastOrDefault() ?? path;
		}

		public string Path { get; }
		public string Name { get; }
	}

	/// <summary>
	/// What the designer remembers about its user between starts. The file is read again before every change, because several designers
	/// can be open, and elements unknown to this version are kept.
	/// </summary>
	public sealed class UserSettings
	{
		private const int MaxRecent = 20;
		private const string Recent = "recent-projects", Hidden = "show-hidden-elements", Empty = "show-empty-slots", AllProperties = "show-all-properties", Namespaces = "show-namespaces", AgentWrites = "agent-may-save", Placement = "window", Editor = "editor-command";
		private readonly string file;

		public static string DefaultFile => FileIn(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

		/// <summary>The settings of the time when the designer was called SteticDesigner are taken over once.</summary>
		internal static string FileIn(string folder)
		{
			string file = Path.Combine(folder, "GtkSharpSteticDesigner", "settings.xml"), old = Path.Combine(folder, "SteticDesigner", "settings.xml");
			try {
				if(!File.Exists(file) && File.Exists(old)) {
					Directory.CreateDirectory(Path.GetDirectoryName(file));
					File.Copy(old, file);
				}
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				// The program works without the settings
			}
			return file;
		}

		/// <summary>Without a file the settings live as long as the window.</summary>
		public UserSettings(string file = null)
		{
			this.file = file;
			try {
				Read(Load());
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				// The program works without the settings
			}
		}

		public IReadOnlyList<RecentProject> RecentProjects { get; private set; } = new RecentProject[0];

		public bool ShowHidden { get; private set; }
		public bool ShowEmpty { get; private set; } = true;
		public bool ShowAllProperties { get; private set; }
		/// <summary>Under the names in the list of views.</summary>
		public bool ShowNamespaces { get; private set; } = true;

		public void SetShowHidden(bool value)
		{
			ShowHidden = value;
			Replace(Load(), new XElement(Hidden, value));
		}

		public void SetShowEmpty(bool value)
		{
			ShowEmpty = value;
			Replace(Load(), new XElement(Empty, value));
		}

		/// <summary>Marks of changed elements.</summary>
		public bool ShowChanges { get; private set; } = true;
		/// <summary>Changes are shown against the last commit, otherwise against the last save.</summary>
		public bool CompareWithCommit { get; private set; } = true;

		public void SetShowChanges(bool value)
		{
			ShowChanges = value;
			Replace(Load(), new XElement("showChanges", value));
		}

		public void SetCompareWithCommit(bool value)
		{
			CompareWithCommit = value;
			Replace(Load(), new XElement("compareWithCommit", value));
		}

		public void SetShowAllProperties(bool value)
		{
			ShowAllProperties = value;
			Replace(Load(), new XElement(AllProperties, value));
		}

		/// <summary>The window is maximized until the user closes it in another state.</summary>
		public bool IsMaximized { get; private set; } = true;
		/// <summary>The place and the size of the window when it is not maximized, null if they are not known.</summary>
		public Rect? WindowBounds { get; private set; }

		public void SetPlacement(bool isMaximized, Rect? bounds)
		{
			IsMaximized = isMaximized;
			WindowBounds = bounds ?? WindowBounds;
			Replace(Load(), new XElement(Placement, new XAttribute("maximized", isMaximized),
				WindowBounds is Rect r ? new[] { new XAttribute("left", r.Left), new XAttribute("top", r.Top), new XAttribute("width", r.Width), new XAttribute("height", r.Height) } : null));
		}

		private void ReadPlacement(XElement window)
		{
			IsMaximized = !bool.TryParse((string)window?.Attribute("maximized"), out bool maximized) || maximized;
			var numbers = new[] { "left", "top", "width", "height" }.Select(n => double.TryParse((string)window?.Attribute(n), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && Math.Abs(v) < 1e6 ? v : double.NaN).ToList();
			WindowBounds = numbers.Any(double.IsNaN) || numbers[2] <= 0 || numbers[3] <= 0 ? (Rect?)null : new Rect(numbers[0], numbers[1], numbers[2], numbers[3]);
		}

		public void SetShowNamespaces(bool value)
		{
			ShowNamespaces = value;
			Replace(Load(), new XElement(Namespaces, value));
		}

		/// <summary>Agents may save their edits and create views.</summary>
		public bool AgentMaySave { get; private set; }

		public void SetAgentMaySave(bool value)
		{
			AgentMaySave = value;
			Replace(Load(), new XElement(AgentWrites, value));
		}

		/// <summary>Opens a file of code, empty for the program associated with it. See EditorCommand.</summary>
		public string EditorCommand { get; private set; } = "";

		public void SetEditorCommand(string value)
		{
			EditorCommand = value;
			Replace(Load(), new XElement(Editor, value));
		}

		private void Replace(XElement root, XElement setting)
		{
			root.Elements(setting.Name).Remove();
			root.Add(setting);
			Save(root);
		}

		/// <summary>Puts a solution or a project at the top of the list.</summary>
		public void Remember(string path) => ChangeRecent(paths => new[] { path }.Concat(paths.Where(p => !IsSame(p, path))).Take(MaxRecent));

		public void Forget(string path) => ChangeRecent(paths => paths.Where(p => !IsSame(p, path)));

		private static bool IsSame(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

		private void ChangeRecent(Func<IEnumerable<string>, IEnumerable<string>> change)
		{
			var root = Load();
			if(file != null)
				ReadRecent(root);
			var paths = change(RecentProjects.Select(p => p.Path)).ToList();
			// The list on the screen is right even if the file cannot be written
			RecentProjects = paths.Select(p => new RecentProject(p)).ToList();
			Replace(root, new XElement(Recent, paths.Select(p => new XElement("project", new XAttribute("path", p)))));
		}

		private void Read(XElement root)
		{
			ReadRecent(root);
			ShowHidden = Flag(root, Hidden, false);
			ShowEmpty = Flag(root, Empty, true);
			ShowAllProperties = Flag(root, AllProperties, false);
			ShowNamespaces = Flag(root, Namespaces, true);
			AgentMaySave = Flag(root, AgentWrites, false);
			ShowChanges = Flag(root, "showChanges", true);
			CompareWithCommit = Flag(root, "compareWithCommit", true);
			EditorCommand = root.Element(Editor)?.Value ?? "";
			ReadPlacement(root.Element(Placement));
		}

		private static bool Flag(XElement root, string name, bool initial) => bool.TryParse(root.Element(name)?.Value, out bool value) ? value : initial;

		private void ReadRecent(XElement root) =>
			RecentProjects = root.Elements(Recent).Elements("project").Select(p => (string)p.Attribute("path")).Where(IsPath).Select(ProjectOf).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => new RecentProject(p)).ToList();

		/// <summary>Earlier versions remembered gui.stetic of a project instead of its csproj.</summary>
		private static string ProjectOf(string path)
		{
			try {
				return path.EndsWith(".stetic", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? ProjectResources.FindProjectFile(path) ?? path : path;
			} catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
				return path;
			}
		}

		private static bool IsPath(string path) => !string.IsNullOrWhiteSpace(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(path);

		private XElement Load()
		{
			try {
				if(file != null && File.Exists(file))
					return XElement.Load(file);
			} catch(XmlException) {
				// A damaged file must not stop the program. Saving leaves a copy of it
			}
			return new XElement("settings");
		}

		private void Save(XElement root)
		{
			if(file == null)
				return;
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			// The file is replaced as a whole, so that a failure in the middle does not damage it
			string fresh = file + ".new";
			root.Save(fresh);
			if(File.Exists(file))
				File.Replace(fresh, file, file + ".bak");
			else
				File.Move(fresh, file);
		}
	}
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	public sealed class ElementNode : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler PropertyChanged;

		public string Id { get; set; }
		public string Type { get; set; }
		public bool IsHidden { get; set; }
		public bool IsExpanded { get; set; } = true;
		public XmlElement Markup { get; set; }
		public List<ElementNode> Children { get; } = new List<ElementNode>();
		public bool IsEmpty => EmptySlot.IsSlot(Id);
		/// <summary>The button or the separator of a toolbar, null for controls.</summary>
		public BarItem Item { get; private set; }
		public bool IsNewButton { get; private set; }
		public string Caption { get; private set; }
		public string ShortType => IsEmpty || Type.Length == 0 ? "" : Type.Substring(Type.LastIndexOf('.') + 1);

		public static ElementNode From(XmlElement widget, bool showEmpty)
		{
			var node = new ElementNode { Id = widget.Id(), Caption = widget.Id(), Type = widget.Class(), Markup = widget, IsHidden = widget.Value("Visible") == "False" };
			var empty = showEmpty ? EmptySlot.Of(widget) : new EmptySlot[0];
			bool isMenuBar = BarItem.IsMenuBar(widget);
			foreach(var child in widget.Elements("child")) {
				if(child["widget"] != null)
					node.Children.Add(From(child["widget"], showEmpty));
				else if(empty.FirstOrDefault(s => s.Child == child) is EmptySlot slot)
					node.Children.Add(Empty(slot, isMenuBar));
			}
			node.Children.AddRange(BarItem.Of(widget).Select(Of));
			node.Children.AddRange(empty.Where(s => s.Child == null).Select(s => Empty(s, isMenuBar)));
			return node;
		}

		private static ElementNode Of(BarItem item)
		{
			var node = new ElementNode {
				Id = item.Id, Caption = item.IsSeparator ? "separator" : item.ActionName, Type = item.Type, Markup = item.Action, Item = item, IsHidden = item.Action?.Value("Visible") == "False"
			};
			node.Children.AddRange(item.Children.Select(Of));
			return node;
		}

		private static ElementNode Empty(EmptySlot slot, bool isMenuBar) => new ElementNode {
			Id = slot.Id, Type = "", IsNewButton = slot.IsButton, Caption = slot.IsButton ? isMenuBar ? "New menu" : "New button" : slot.IsCell ? $"empty: row {slot.Row + 1}, column {slot.Column + 1}" : "empty"
		};

		/// <summary>The picture file from the control library.</summary>
		public byte[] Icon { get; private set; }
		/// <summary>An outline shown instead of a picture. Neither is known until the libraries are read.</summary>
		public string Shape { get; private set; }

		internal void SetIcon(byte[] icon, string shape)
		{
			if(Icon == icon && Shape == shape)
				return;
			Icon = icon;
			Shape = shape;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}

		public IEnumerable<ElementNode> All() => new[] { this }.Concat(Children.SelectMany(c => c.All()));
	}

	/// <summary>A row of the property editor.</summary>
	public sealed class DetailRow : INotifyPropertyChanged
	{
		private readonly Func<DetailRow, string, Task> commit;

		public DetailRow(PropertyEntry entry, Func<DetailRow, string, Task> commit)
		{
			Entry = entry;
			this.commit = commit;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		public PropertyEntry Entry { get; private set; }
		public string Name => Entry.Name == "DesignWidth" ? "Design width" : Entry.Name == "DesignHeight" ? "Design height" : Entry.Name;
		public bool IsSet => Entry.IsSet;
		public bool CanReset => Entry.IsSet && Entry.Group != PropertyGroup.Element && !(Entry.Group == PropertyGroup.Packing && Entry.Name == "Position");
		/// <summary>The event has a handler, whose method can be shown.</summary>
		public bool CanOpenHandler => Entry.Group == PropertyGroup.Event && Entry.Value.Length > 0;

		private bool isWithoutMethod;

		/// <summary>The code does not have the method of the handler yet.</summary>
		public bool IsWithoutMethod
		{
			get => isWithoutMethod;
			set {
				if(isWithoutMethod == value)
					return;
				isWithoutMethod = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
			}
		}

		public string HandlerButton => IsWithoutMethod ? "+" : "→";
		public string HandlerTip => IsWithoutMethod ? "The code does not have this method. Create it and open it" : "Go to the method in the code";
		public string Kind => Entry.IsReadOnly ? "ReadOnly" : Entry.Kind.ToString();
		public string ShownFlags => Entry.Value.Length == 0 || Entry.Value == "0" ? "(none)" : Entry.Value;
		public bool CanTranslate => Entry.IsTranslated != null && !Entry.IsReadOnly;
		public bool IsTranslated
		{
			get => Entry.IsTranslated == true;
			set => translate?.Invoke(this, value);
		}
		internal Func<DetailRow, bool, Task> translate;
		public IReadOnlyList<string> Options => Entry.Options;

		public string Group
		{
			get {
				switch(Entry.Group) {
					case PropertyGroup.Element: return "Element";
					case PropertyGroup.Property: return "Properties";
					case PropertyGroup.Packing: return "Packing";
					default: return "Events";
				}
			}
		}

		public string Value
		{
			get => Entry.Value;
			set {
				if((value ?? "") != Entry.Value)
					commit(this, value ?? "");
			}
		}

		public bool Flag
		{
			get => Entry.Value == "True";
			set => Value = value ? "True" : "False";
		}

		internal bool IsSameAs(PropertyEntry other) => Entry.Group == other.Group && Entry.Name == other.Name && Entry.Kind == other.Kind && Entry.IsReadOnly == other.IsReadOnly;

		internal void Update(PropertyEntry entry)
		{
			if(entry.Value != Entry.Value)
				isWithoutMethod = false;
			Entry = entry;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}
	}

	/// <summary>A category of controls in the list.</summary>
	public sealed class PaletteGroup : INotifyPropertyChanged
	{
		private bool isExpanded, isSelected;

		public PaletteGroup(string name, bool isExpanded)
		{
			Name = name;
			this.isExpanded = isExpanded;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		public string Name { get; }
		/// <summary>Additional information shown after the name.</summary>
		public string Note { get; private set; } = "";

		internal void SetNote(string note)
		{
			if(note == Note)
				return;
			Note = note;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
		}

		public bool IsExpanded
		{
			get => isExpanded;
			set {
				isExpanded = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
			}
		}

		/// <summary>The header is selected instead of rows. Used for projects.</summary>
		public bool IsSelected
		{
			get => isSelected;
			set {
				isSelected = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
			}
		}
	}

	public sealed class PaletteItem
	{
		public PaletteGroup Group { get; set; }
		/// <summary>The picture file from the control library.</summary>
		public byte[] Icon { get; set; }
		/// <summary>An outline shown instead of a picture if the library does not provide one.</summary>
		public string Shape { get; set; }
		public bool ShowNamespace { get; set; }
		public string Type { get; set; }
		public string Name => Type.Substring(Type.LastIndexOf('.') + 1);
		public string Namespace => Type.Contains(".") ? Type.Substring(0, Type.LastIndexOf('.')) : "";
	}

	/// <summary>A row of the view list.</summary>
	public sealed class ViewItem : INotifyPropertyChanged
	{
		private bool isModified;

		internal ViewItem(OpenedProject project, string id)
		{
			Project = project;
			Id = id;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		internal OpenedProject Project { get; }
		public string Id { get; }
		public string Name => Id.Substring(Id.LastIndexOf('.') + 1);
		public string Namespace => Id.Substring(0, Math.Max(0, Id.LastIndexOf('.')));
		public PaletteGroup Group => Project.Group;
		/// <summary>The generated code. The file may be missing.</summary>
		public string CodeFile => Path.GetFullPath(DesignerModel.CodeFile(Project, Id));

		/// <summary>The state of the code file in git.</summary>
		public GitState Git { get; private set; }
		/// <summary>How the code differs from the saved markup, empty if it does not.</summary>
		public string Mismatch { get; private set; } = "";

		public bool IsGitModified => Git.HasFlag(GitState.Modified);
		public bool IsAdded => Git.HasFlag(GitState.Added);
		public bool IsDeleted => Git.HasFlag(GitState.Deleted);
		public bool IsStaged => Git.HasFlag(GitState.Staged);
		public bool IsMismatched => Mismatch.Length > 0;
		/// <summary>The files differ from what they should be. Unsaved edits are not in the files yet and have their own dot.</summary>
		public bool IsMarked => Git != GitState.None || IsMismatched;
		/// <summary>The values of the git states are the same.</summary>
		public ViewMarks Marks => (ViewMarks)Git | (IsMismatched ? ViewMarks.Mismatched : ViewMarks.None) | (IsModified ? ViewMarks.Unsaved : ViewMarks.None);

		public string Description
		{
			get {
				var lines = new List<string> { Id };
				if(Git != GitState.None)
					lines.Add("The code file in git: " + Git.ToString().ToLowerInvariant());
				if(IsMismatched)
					lines.Add(Mismatch);
				return string.Join("\n", lines);
			}
		}

		internal void Mark(GitState git, string mismatch)
		{
			if(git == Git && mismatch == Mismatch)
				return;
			Git = git;
			Mismatch = mismatch;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
		}

		public bool IsModified
		{
			get => isModified;
			internal set {
				if(value == isModified)
					return;
				isModified = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModified)));
			}
		}

		public override string ToString() => Id;
	}

	internal sealed class Tools
	{
		public TypeCatalog Catalog;
		public Conventions Conventions;
		public IReadOnlyList<string> Libraries;
		public readonly Dictionary<string, SteticDocument> Built = new Dictionary<string, SteticDocument>();
	}

	/// <summary>Library files with their time and size.</summary>
	internal sealed class LibraryState
	{
		private readonly Dictionary<string, string> stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public LibraryState(IEnumerable<string> files)
		{
			foreach(var file in files) {
				var info = new FileInfo(file);
				stamps[file] = info.Exists ? info.LastWriteTimeUtc.Ticks + " " + info.Length : "";
			}
		}

		public IEnumerable<string> Names => stamps.Keys.Select(Path.GetFileNameWithoutExtension);
		public IEnumerable<string> ChangedSince(LibraryState old) => stamps.Where(s => !old.stamps.TryGetValue(s.Key, out var stamp) || stamp != s.Value).Select(s => Path.GetFileNameWithoutExtension(s.Key));
		public bool IsSameAs(LibraryState other) => stamps.Count == other.stamps.Count && !ChangedSince(other).Any();
		/// <summary>While a project is being rebuilt, its library does not exist for some time.</summary>
		public bool HasAllOf(LibraryState old) => old.Names.All(n => Names.Contains(n, StringComparer.OrdinalIgnoreCase)) && !stamps.ContainsValue("");
	}

	/// <summary>Marks of views in the list. The first ones are the states of the code file in git.</summary>
	[Flags]
	public enum ViewMarks { None = 0, Modified = GitState.Modified, Added = GitState.Added, Deleted = GitState.Deleted, Staged = GitState.Staged, Mismatched = 16, Unsaved = 32 }

	/// <summary>New code for a view whose code file differs from the markup.</summary>
	public sealed class CodeUpdate
	{
		internal OpenedProject Project;
		internal SnapshotEntry Entry;
		public string Id { get; internal set; }
		public IReadOnlyList<string> Differences { get; internal set; } = new string[0];
		/// <summary>Event handlers and elements that disappear from the code.</summary>
		public IReadOnlyList<string> Losses { get; internal set; } = new string[0];
		/// <summary>What the changed lines mean, for the user.</summary>
		public string Description { get; private set; } = "The code file does not exist and will be created.";
		public IReadOnlyList<DiffLine> Lines { get; private set; } = new DiffLine[0];

		internal void Compare(string code)
		{
			Differences = CodeComparer.Differences(code, Entry.Code);
			Losses = CodeLosses.Find(Differences);
			bool isMoved = Differences.Any(d => d[0] == '~');
			Lines = isMoved ? CodeComparer.Moved(code, Entry.Code) : CodeComparer.Ordered(code, Entry.Code);
			Description = isMoved ? "The statements are the same, only their order or the variables they use are different:"
				: "Red lines disappear from the code, green lines are added:";
		}
	}

	/// <summary>A view affected by a new version of a library.</summary>
	public sealed class ImpactItem
	{
		internal OpenedProject Project;
		internal LibraryImpact Impact;
		public string Id { get; internal set; }
		public string Text => Impact.Text;
		public string Details => string.Join("\n", Impact.Differences.Take(25));
		public bool CanUpdate => Impact.IsCodeChanged && !Project.Modified.Contains(Id);
	}

	/// <summary>An opened gui.stetic with its unsaved edits. A solution has several of them.</summary>
	internal sealed class OpenedProject
	{
		private SteticDocument document;
		private List<ViewItem> items;

		public OpenedProject(string steticFile, SolutionProject info, SteticDocument document)
		{
			SteticFile = steticFile;
			Info = info;
			Name = info?.Name ?? Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(steticFile)));
			this.document = document;
			Group = new PaletteGroup(Name, false);
		}

		public readonly string SteticFile, Name;
		public SolutionProject Info;
		public readonly PaletteGroup Group;
		public readonly Dictionary<string, ViewEditor> Editors = new Dictionary<string, ViewEditor>();
		public readonly Dictionary<string, IReadOnlyDictionary<string, string>> Defaults = new Dictionary<string, IReadOnlyDictionary<string, string>>();
		/// <summary>Views and the shared file whose markup is saved but the code is not.</summary>
		public readonly HashSet<string> PendingCode = new HashSet<string>();
		/// <summary>The text of outdated code files that the user has agreed to replace, by view.</summary>
		public readonly Dictionary<string, string> Agreed = new Dictionary<string, string>();
		/// <summary>Null until the project is needed for the first time.</summary>
		public Task<Tools> Tools;
		public Tools Ready;
		public IReadOnlyList<string> Conflicts = new string[0], Modified = new string[0];
		/// <summary>The libraries the project was last read with, null until that is known.</summary>
		public LibraryState Libraries;
		/// <summary>The code of the views with the libraries the user has already seen, and with the newest ones.</summary>
		public Dictionary<string, SnapshotEntry> Accepted, Current;
		/// <summary>Views whose saved markup may no longer be the one in Current.</summary>
		public readonly HashSet<string> Stale = new HashSet<string>();
		/// <summary>The result of the last comparison of a code file: what was compared, and the difference.</summary>
		public Dictionary<string, Tuple<string, SnapshotEntry, string>> Compared = new Dictionary<string, Tuple<string, SnapshotEntry, string>>();

		public SteticDocument Document
		{
			get => document;
			set {
				if(document != null)
					Stale.UnionWith(value.Views.Select(v => v.Id));
				document = value;
				var old = items;
				items = null;
				// The marks stay until they are read again
				if(old != null)
					foreach(var pair in old.Join(Items, o => o.Id, n => n.Id, Tuple.Create))
						pair.Item2.Mark(pair.Item1.Git, pair.Item1.Mismatch);
			}
		}

		public IReadOnlyList<ViewItem> Items => items ?? (items = document.Views.Select(v => new ViewItem(this, v.Id) { IsModified = Modified.Contains(v.Id) }).OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToList());

		public void UpdateModified()
		{
			var before = Modified;
			Modified = document.Views.Where(v => v.IsModified).Select(v => v.Id).Concat(PendingCode).Distinct().ToArray();
			Stale.UnionWith(before.Except(Modified));
			foreach(var item in Items)
				item.IsModified = Modified.Contains(item.Id);
			var notes = new List<string>();
			if(Modified.Count > 0)
				notes.Add(Modified.Count + " unsaved");
			if(IsInSubmodule)
				notes.Add("submodule " + Info.Submodule);
			Group.SetNote(string.Join(", ", notes));
		}

		public bool IsInSubmodule => !string.IsNullOrEmpty(Info?.Submodule);
	}

	/// <summary>The state of the window without the window itself: what is open, selected, drawn and changed.</summary>
	public sealed partial class DesignerModel : INotifyPropertyChanged, IDisposable
	{
		/// <summary>The controls of the palette of Stetic, the most common ones first.</summary>
		private static readonly string[] standard = {
			"Gtk.VBox", "Gtk.HBox", "Gtk.Table", "Gtk.Label", "Gtk.Button", "Gtk.Entry", "Gtk.CheckButton", "Gtk.RadioButton", "Gtk.ToggleButton", "Gtk.SpinButton", "Gtk.ComboBox",
			"Gtk.TreeView", "Gtk.TextView", "Gtk.ScrolledWindow", "Gtk.Notebook", "Gtk.Frame", "Gtk.Expander", "Gtk.HPaned", "Gtk.VPaned", "Gtk.HSeparator", "Gtk.VSeparator", "Gtk.Image", "Gtk.ProgressBar", "Gtk.EventBox", "Gtk.Alignment",
			"Gtk.HButtonBox", "Gtk.VButtonBox", "Gtk.Fixed", "Gtk.Arrow", "Gtk.Calendar", "Gtk.ColorButton", "Gtk.ColorSelection", "Gtk.ComboBoxEntry", "Gtk.DrawingArea", "Gtk.FileChooserButton", "Gtk.FileChooserWidget",
			"Gtk.FontButton", "Gtk.FontSelection", "Gtk.HScale", "Gtk.VScale", "Gtk.HScrollbar", "Gtk.VScrollbar", "Gtk.IconView", "Gtk.NodeView", "Gtk.MenuBar", "Gtk.Toolbar", "Gtk.Statusbar"
		};

		private const string Containers = "Containers", Widgets = "Widgets", Others = "Other", OwnViews = "Project views";
		/// <summary>Containers in the palette of Stetic itself. The other GTK# classes have the category widget there.</summary>
		private static readonly HashSet<string> containers = new HashSet<string> {
			"Gtk.Alignment", "Gtk.EventBox", "Gtk.Expander", "Gtk.Fixed", "Gtk.Frame", "Gtk.HBox", "Gtk.HButtonBox", "Gtk.HPaned", "Gtk.Notebook", "Gtk.ScrolledWindow",
			"Gtk.Table", "Gtk.VBox", "Gtk.VButtonBox", "Gtk.VPaned"
		};

		/// <summary>Simple 16x16 outlines of our own for controls without an icon in the libraries.</summary>
		private static readonly Dictionary<string, string> shapes = new Dictionary<string, string> {
			["Gtk.HPaned"] = "M1.5,2.5 H14.5 V13.5 H1.5 Z M7,2.5 V13.5 M9,2.5 V13.5",
			["Gtk.VPaned"] = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,7 H14.5 M1.5,9 H14.5",
			["Gtk.HButtonBox"] = "M1.5,5.5 H7 V10.5 H1.5 Z M9,5.5 H14.5 V10.5 H9 Z",
			["Gtk.VButtonBox"] = "M3.5,2 H12.5 V6.5 H3.5 Z M3.5,9.5 H12.5 V14 H3.5 Z",
			["Gtk.ScrolledWindow"] = "M1.5,1.5 H14.5 V14.5 H1.5 Z M11.5,1.5 V11.5 H1.5 M13,4 V7",
			["Gtk.Frame"] = "M3,3.5 H1.5 V14.5 H14.5 V3.5 H9 M4,3.5 H8",
			["Gtk.Expander"] = "M2,4 L6,4 L4,8 Z M8,6 H14.5 M2,11.5 H14.5",
			["Gtk.Alignment"] = "M1.5,1.5 H14.5 V14.5 H1.5 Z M5,5 H11 V11 H5 Z",
			["Gtk.Fixed"] = "M1.5,1.5 H14.5 V14.5 H1.5 Z M3.5,4 H8 V7 H3.5 Z M8,9 H12.5 V12 H8 Z",
			["Gtk.Toolbar"] = "M1.5,4.5 H14.5 V11.5 H1.5 Z M3.5,6.5 H6 V9.5 H3.5 Z M8,6.5 H10.5 V9.5 H8 Z",
			["Gtk.Action"] = "M2.5,4.5 H13.5 V11.5 H2.5 Z M5,8 H11",
			["Gtk.ToggleAction"] = "M2.5,4.5 H13.5 V11.5 H2.5 Z M5,8 L7,10 L11,6",
			["Gtk.RadioAction"] = "M2.5,4.5 H13.5 V11.5 H2.5 Z M8,6.5 L9.5,8 L8,9.5 L6.5,8 Z",
			["Gtk.Statusbar"] = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,10.5 H14.5 M3.5,12 H8",
			["Gtk.Arrow"] = "M5,3 L11,8 L5,13 Z",
			["Gtk.Calendar"] = "M1.5,3 H14.5 V14 H1.5 Z M1.5,6 H14.5 M5.8,6 V14 M10.2,6 V14 M1.5,10 H14.5"
		};
		private const string ViewShape = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5.5 H14.5";
		/// <summary>A cube for GTK controls that have no icon of their own.</summary>
		private const string ControlShape = "M8,1.5 L14,4.8 V11.2 L8,14.5 L2,11.2 V4.8 Z M2,4.8 L8,8 L14,4.8 M8,8 V14.5";
		private const string SeparatorShape = "M8,2.5 V13.5";
		private const string EmptyShape = "M2.5,2.5 H13.5 V13.5 H2.5 Z";

		private readonly Dictionary<string, PaletteGroup> paletteGroups = new Dictionary<string, PaletteGroup>();
		private Dictionary<PaletteGroup, bool> expandedBeforeSearch;
		private readonly RenderClient renderer;
		private readonly Func<string, SteticSolution, TypeCatalog> openCatalog;
		private readonly Stack<Tuple<OpenedProject, string, string>> history = new Stack<Tuple<OpenedProject, string, string>>();
		private Dictionary<OpenedProject, bool> projectsBeforeSearch;
		private ViewMarks filter;
		private SteticSolution solution;
		/// <summary>In a solution, dependencies come before the projects that use them.</summary>
		private IReadOnlyList<OpenedProject> projects = new OpenedProject[0];
		/// <summary>The project of the open view.</summary>
		private OpenedProject project;
		private string search = "", paletteSearch = "";
		private bool groupByNamespace;
		private bool showHidden, showAll, showEmpty = true;
		private int version;
		private string codeView;

		private SteticDocument document => project?.Document;
		private Tools ready => project?.Ready;

		public DesignerModel(RenderClient renderer, Func<string, TypeCatalog> openCatalog) : this(renderer, (file, solution) => openCatalog(file)) { }

		public DesignerModel(RenderClient renderer, Func<string, SteticSolution, TypeCatalog> openCatalog)
		{
			this.renderer = renderer;
			this.openCatalog = openCatalog;
			Tabs = new ReadOnlyObservableCollection<ViewTab>(tabs);
		}

		public event PropertyChangedEventHandler PropertyChanged;

		/// <summary>gui.stetic of the project whose view is open.</summary>
		public string SteticFile => project?.SteticFile;
		public IReadOnlyList<string> SteticFiles => projects.Select(p => p.SteticFile).ToList();
		public bool IsSolution => solution != null;
		private string projectFile;
		/// <summary>The solution, or the csproj if a single project is open.</summary>
		public string OpenedFile => solution?.File ?? (project == null ? null : projectFile ?? SteticFile);
		public string CurrentView { get; private set; }
		public ElementNode Root { get; private set; }
		public ElementNode Selected { get; private set; }
		public RenderResult Picture { get; private set; }
		public string CodeStatus { get; private set; } = "";
		public IReadOnlyList<string> CodeDifferences { get; private set; } = new string[0];
		public string Error { get; private set; } = "";
		public bool IsBusy { get; private set; }
		public IReadOnlyList<DetailRow> Details { get; private set; } = new DetailRow[0];
		/// <summary>Views changed both here and on disk.</summary>
		public IReadOnlyList<string> Conflicts => projects.SelectMany(p => p.Conflicts).ToArray();

		public IReadOnlyList<string> ModifiedViews => projects.SelectMany(p => p.Modified).ToArray();
		/// <summary>What saving will write, by project. Submodules are committed separately, so they are named.</summary>
		public string UnsavedProjects => !IsSolution || !IsModified ? "" : "Unsaved: " + string.Join(", ", projects.Where(p => p.Modified.Count > 0)
			.Select(p => p.Name + " (" + p.Modified.Count + (p.IsInSubmodule ? ", submodule " + p.Info.Submodule : "") + ")"));
		public bool IsModified => ModifiedViews.Count > 0;
		public bool CanUndo => CurrentEditor?.CanUndo == true;
		public bool CanRedo => CurrentEditor?.CanRedo == true;
		public bool CanEditSelected => Selected != null && Selected != Root && !Selected.IsEmpty;
		/// <summary>Buttons of toolbars are not controls, the clipboard does not take them.</summary>
		public bool CanCopySelected => CanEditSelected && Selected.Item == null;
		/// <summary>A toolbar, its item or its empty place is selected.</summary>
		public bool CanAddToBar => Selected != null && (Selected.Item != null || Selected.IsNewButton || BarItem.IsBar(Selected.Markup));
		public bool CanDeleteSelected => Selected != null && Selected != Root;

		public IReadOnlyList<string> Views => ViewItems.Select(i => i.Id).ToList();
		/// <summary>Found views by project: the biggest project first, the others by name.</summary>
		public IReadOnlyList<ViewItem> ViewItems => projects.OrderBy(p => p != Biggest).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).SelectMany(p => p.Items).Where(i => (filter == ViewMarks.None || (i.Marks & filter) != 0) && Matches(i.Id, search)).ToList();
		public ViewItem CurrentItem => CurrentView == null ? null : project.Items.FirstOrDefault(i => i.Id == CurrentView);
		private OpenedProject Biggest => projects.OrderByDescending(p => p.Document.Views.Count).FirstOrDefault();
		public IReadOnlyList<string> Problems => Picture?.Problems ?? new List<string>();

		public string Search
		{
			get => search;
			set {
				search = value ?? "";
				ExpandFound();
				Changed();
				Changed(nameof(Views));
			}
		}

		/// <summary>Shows only the views with at least one of these marks. The search narrows them further.</summary>
		public ViewMarks Filter
		{
			get => filter;
			set {
				if(value == filter)
					return;
				filter = value;
				ExpandFound();
				Changed();
				Changed(nameof(Views));
			}
		}

		/// <summary>Found views must be visible at once, and after that the projects return to their previous state.</summary>
		private void ExpandFound()
		{
			bool isActive = search.Length > 0 || filter != ViewMarks.None;
			if(isActive && projectsBeforeSearch == null) {
				projectsBeforeSearch = projects.ToDictionary(p => p, p => p.Group.IsExpanded);
				foreach(var opened in projects)
					opened.Group.IsExpanded = true;
			} else if(!isActive && projectsBeforeSearch != null) {
				foreach(var pair in projectsBeforeSearch)
					pair.Key.Group.IsExpanded = pair.Value || pair.Key == project;
				projectsBeforeSearch = null;
			}
		}

		/// <summary>Makes the open view visible in the list. The search and the filter are cleared only if they hide it.</summary>
		public void RevealCurrent()
		{
			if(CurrentItem == null)
				return;
			if(!Matches(CurrentItem.Id, search))
				Search = "";
			if((CurrentItem.Marks & filter) == 0)
				Filter = ViewMarks.None;
			project.Group.IsExpanded = true;
		}

		public string PaletteSearch
		{
			get => paletteSearch;
			set {
				paletteSearch = value ?? "";
				// Search results must be visible at once, and after the search the groups return to their previous state
				if(paletteSearch.Length > 0 && expandedBeforeSearch == null) {
					expandedBeforeSearch = paletteGroups.Values.ToDictionary(g => g, g => g.IsExpanded);
					foreach(var group in paletteGroups.Values)
						group.IsExpanded = true;
				} else if(paletteSearch.Length == 0 && expandedBeforeSearch != null) {
					foreach(var pair in expandedBeforeSearch)
						pair.Key.IsExpanded = pair.Value;
					expandedBeforeSearch = null;
				}
				Changed();
				Changed(nameof(Palette));
			}
		}

		/// <summary>Controls already used in the project, frequent ones first, then the other standard and library ones and the project views.</summary>
		public IReadOnlyList<PaletteItem> Palette
		{
			get {
				if(ready == null || document == null)
					return new PaletteItem[0];
				var own = OwnControls(project);
				var crowded = new HashSet<string>(own.Select(v => new PaletteItem { Type = v }.Namespace));
				return ControlsOf(project, ready).Where(t => Matches(t, paletteSearch)).Select(t => NewItem(t, own.Contains(t), crowded))
					.OrderBy(i => Order(i.Group.Name)).ThenBy(i => i.Group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
			}
		}

		private static HashSet<string> OwnControls(OpenedProject opened) => new HashSet<string>(opened.Document.Views.Where(v => v.Element.Class() == "Gtk.Bin").Select(v => v.Id));

		/// <summary>The types that can be added to the views of a project, in the order of the palette.</summary>
		internal IEnumerable<string> ControlsOf(OpenedProject opened, Tools tools)
		{
			var own = OwnControls(opened);
			return tools.Conventions.Classes.Where(c => !own.Contains(c.Key) && c.Key != "Gtk.Bin" && c.Key != "Gtk.Viewport" && tools.Catalog.Is(c.Key, "Gtk.Widget") && !tools.Catalog.Is(c.Key, "Gtk.Window"))
				.OrderByDescending(c => c.Value).Select(c => c.Key)
				.Concat(standard.Where(b => tools.Catalog.Find(b) != null)).Concat(tools.Catalog.PaletteTypes.Where(t => !own.Contains(t))).Concat(own.OrderBy(i => i, StringComparer.OrdinalIgnoreCase)).Distinct();
		}

		/// <summary>Group controls by namespace instead of category.</summary>
		public bool GroupByNamespace
		{
			get => groupByNamespace;
			set {
				groupByNamespace = value;
				Changed();
				Changed(nameof(Palette));
			}
		}

		private PaletteItem NewItem(string type, bool isView, ICollection<string> crowded)
		{
			var item = new PaletteItem { Type = type, ShowNamespace = !groupByNamespace, Icon = ready.Catalog.Icon(type) };
			if(item.Icon == null)
				item.Shape = ShapeOf(type, isView);
			// There are hundreds of views, so their groups are collapsed at first
			item.Group = groupByNamespace ? Group(item.Namespace.Length > 0 ? item.Namespace : "No namespace", !crowded.Contains(item.Namespace)) : Group(Category(type, isView), !isView);
			return item;
		}

		private static string ShapeOf(string type, bool isView) => shapes.TryGetValue(type, out var shape) ? shape : isView ? ViewShape : ControlShape;

		/// <summary>Gives the elements of the tree the same icons as in the list of controls.</summary>
		private void ShowIcons()
		{
			if(Root == null || ready == null)
				return;
			foreach(var node in Root.All()) {
				var icon = node.IsEmpty || node.Item != null ? null : ready.Catalog.Icon(node.Type);
				node.SetIcon(icon, icon != null ? null : node.IsEmpty ? EmptyShape : node.Item?.IsSeparator == true ? SeparatorShape : ShapeOf(node.Type, node == Root || FindProject(node.Type) != null));
			}
		}

		/// <summary>The category from the class attribute, as in the MonoDevelop palette. For GTK# controls Stetic itself defines it.</summary>
		private string Category(string type, bool isView)
		{
			string own = ready.Catalog.Find(type)?.Category;
			return containers.Contains(type) || own == "container" ? Containers
				: type.StartsWith("Gtk.") || own == "widget" ? Widgets
				: own ?? (isView ? OwnViews : Others);
		}

		private int Order(string category) => groupByNamespace ? (category == "Gtk" ? 0 : 1) : category == Containers ? 0 : category == Widgets ? 1 : category == Others ? 3 : category == OwnViews ? 4 : 2;

		private PaletteGroup Group(string name, bool isExpanded)
		{
			// The state of the groups is remembered separately for each grouping
			string key = (groupByNamespace ? "namespace " : "category ") + name;
			if(!paletteGroups.TryGetValue(key, out var group)) {
				paletteGroups[key] = group = new PaletteGroup(name, isExpanded || expandedBeforeSearch != null);
				if(expandedBeforeSearch != null)
					expandedBeforeSearch[group] = isExpanded;
			}
			return group;
		}

		public void ExpandProjects(bool expanded)
		{
			foreach(var opened in projects)
				opened.Group.IsExpanded = expanded;
		}

		public void ExpandPalette(bool expanded)
		{
			foreach(var group in paletteGroups.Where(g => g.Key.StartsWith(groupByNamespace ? "namespace " : "category ")))
				group.Value.IsExpanded = expanded;
		}

		public bool ShowHidden => showHidden;
		public bool ShowEmpty => showEmpty;

		public bool ShowAllProperties
		{
			get => showAll;
			set {
				showAll = value;
				Changed();
				UpdateDetails();
			}
		}

		private static bool Matches(string id, string search) => search.Split(' ').All(part => id.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
		private ViewEditor CurrentEditor => CurrentView != null && project.Editors.TryGetValue(CurrentView, out var editor) ? editor : null;

		#region Opening and viewing

		/// <summary>The file belongs to an opened project, so opening it only switches to its view.</summary>
		public bool IsOpened(string path) => Find(path) != null;

		private OpenedProject Find(string path)
		{
			if(SteticSolution.IsSolution(path))
				return string.Equals(solution?.File, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ? project : null;
			try {
				string file = SteticProject.FindSteticFile(path);
				return projects.FirstOrDefault(p => p.SteticFile.Equals(file, StringComparison.OrdinalIgnoreCase));
			} catch(Exception ex) when(IsFileProblem(ex)) {
				return null;
			}
		}

		/// <summary>
		/// Why the user cannot open this file, null if it is a solution, a project, its folder or a file of a view passed by the IDE.
		/// Markup is opened only together with its project.
		/// </summary>
		public static string FindOpenProblem(string path)
		{
			if(!File.Exists(path) && !Directory.Exists(path))
				return "Not found: " + path;
			if(SteticSolution.IsSolution(path))
				return null;
			if(path.EndsWith(".stetic", StringComparison.OrdinalIgnoreCase))
				return "Open the solution or the project instead of " + path;
			try {
				string found = ProjectResources.FindProjectFile(SteticProject.FindSteticFile(path));
				if(found == null)
					return "There is no project for " + path;
				// The search goes up through the folders and may come to another project
				return path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && !Path.GetDirectoryName(Path.GetFullPath(path)).Equals(Path.GetDirectoryName(found), StringComparison.OrdinalIgnoreCase)
					? "The project has no Stetic views: " + path : null;
			} catch(FileNotFoundException) {
				return "There are no Stetic views in " + path;
			} catch(Exception ex) when(IsFileProblem(ex)) {
				return ex.Message;
			}
		}

		/// <summary>Accepts everything a project can be found by, also gui.stetic. What the user gives is checked before.</summary>
		public async Task OpenAsync(string path)
		{
			LoadingProgress progress = null;
			try {
				var found = Find(path);
				if(found == null) {
					progress = BeginLoading("Opening " + Path.GetFileName(path.TrimEnd('\\', '/')), 0, 0, Opened);
					SteticSolution opened = null;
					string single = null;
					var fresh = await Task.Run(() => {
						if(!SteticSolution.IsSolution(path)) {
							string file = SteticProject.FindSteticFile(path);
							single = ProjectResources.FindProjectFile(file);
							return new[] { new OpenedProject(file, null, SteticDocument.Load(file)) };
						}
						opened = SteticSolution.Load(path);
						progress.Expect(opened.Projects.Count);
						return opened.Projects.AsParallel().AsOrdered().Select(p => {
							var read = new OpenedProject(p.SteticFile, p, SteticDocument.Load(p.SteticFile));
							progress.Step();
							return read;
						}).ToArray();
					});
					renderer.Restart();
					version++;
					IsBusy = false;
					solution = opened;
					projectFile = single;
					projects = fresh;
					project = Biggest;
					project.Group.IsExpanded = true;
					history.Clear();
					projectsBeforeSearch = null;
					search = "";
					filter = ViewMarks.None;
					changedFiles.Clear();
					seenFiles = pendingFiles = null;
					solutionChanged = false;
					tabs.Clear();
					CloseView();
					ForgetClosed();
					ResetLibraries(project);
					Changed(nameof(Search));
				} else if(!SteticSolution.IsSolution(path) && found != project && SteticProject.FindViewForFile(found.Document, path) == null) {
					// The project itself was asked for: its views are shown in the list
					found.Group.IsExpanded = true;
				}
				Error = "";
			} catch(Exception ex) when(IsFileProblem(ex) || ex is AggregateException && IsFileProblem(ex.GetBaseException())) {
				Fail(ex.GetBaseException().Message);
				return;
			} finally {
				EndLoading(progress);
			}
			Changed(nameof(SteticFile));
			Changed(nameof(Views));
			Changed(nameof(Palette));
			Changed(nameof(ChangedOnDisk));
			Changed(nameof(Filter));
			Changed(nameof(MismatchSummary));
			Changed(nameof(MismatchCount));
			Changed(nameof(HasMismatches));
			ShowImpacts();
			Notify();
			var target = Find(path) ?? project;
			string view = SteticSolution.IsSolution(path) ? null : SteticProject.FindViewForFile(target.Document, path);
			if(view != null)
				await ShowAsync(target, view);
		}

		private void CloseView()
		{
			CurrentView = null;
			Root = Selected = null;
			Picture = null;
			CodeStatus = "";
			CodeDifferences = new string[0];
			// The code that is being generated is not needed any more
			codeCheck++;
			SetCodeText(null, "", null, null);
		}

		public Task ShowAsync(string view) => ShowAsync(FindProject(view), view);
		public Task ShowAsync(ViewItem item) => ShowAsync(item.Project, item.Id);

		/// <summary>The project that has a view. The current one goes first.</summary>
		private OpenedProject FindProject(string view) => new[] { project }.Concat(projects).FirstOrDefault(p => p?.Document.FindView(view) != null);

		private Task ShowAsync(OpenedProject target, string view)
		{
			bool switched = target != project;
			RememberTab();
			project = target;
			if(target.Tools == null)
				ResetLibraries(target);
			target.Group.IsExpanded = true;
			CurrentView = view;
			Root = ElementNode.From(document.FindView(view).Element, showEmpty);
			ShowIcons();
			RestoreTab(OpenTab(target, view));
			if(switched)
				Changed(nameof(Palette));
			Notify();
			return RefreshAsync();
		}

		/// <summary>The class of the selected element is a view of an opened project.</summary>
		public bool CanOpenControl => Selected != null && Selected != Root && !Selected.IsEmpty && FindProject(Selected.Type) != null;

		/// <summary>Opens the view of the selected control, also from another project.</summary>
		public async Task<bool> OpenControlAsync()
		{
			if(!CanOpenControl)
				return false;
			string type = Selected.Type;
			history.Push(Tuple.Create(project, CurrentView, Selected.Id));
			await ShowAsync(FindProject(type), type);
			return true;
		}

		public bool CanGoBack => history.Count > 0;

		/// <summary>Returns from the view of a control to the place it was opened from.</summary>
		public async Task GoBackAsync()
		{
			while(history.Count > 0) {
				var place = history.Pop();
				if(place.Item1.Document.FindView(place.Item2) == null)
					continue;
				await ShowAsync(place.Item1, place.Item2);
				if(project == place.Item1 && CurrentView == place.Item2)
					await SelectAsync(place.Item3);
				return;
			}
			NotifyState();
		}

		public async Task SelectAsync(string id)
		{
			var node = Root?.All().FirstOrDefault(n => n.Id == id);
			if(node == null || node == Selected)
				return;
			// The picture shows the menus on the way to the selected item
			bool menus = Selected?.Item != null || node.Item != null;
			Selected = node;
			Changed(nameof(Selected));
			Changed(nameof(CanEditSelected));
			Changed(nameof(CanOpenControl));
			Changed(nameof(CanAddToBar));
			UpdateDetails();
			Changed(nameof(SelectionBounds));
			var known = node.IsEmpty || node.Item != null ? Task.CompletedTask : LoadDefaultsAsync(project, node.Type);
			// The tab is switched even when its label is selected: the label itself is always visible
			if(menus || SelectionBounds == null || (node.Markup?.ParentNode as XmlElement)?["packing"]?.Value("type") == "tab")
				await DrawAsync(++version);
			await known;
		}

		public Task SetShowHiddenAsync(bool value)
		{
			showHidden = value;
			return CurrentView == null ? Task.CompletedTask : DrawAsync(++version);
		}

		public Task SetShowEmptyAsync(bool value)
		{
			showEmpty = value;
			if(CurrentView == null)
				return Task.CompletedTask;
			// Select the container instead of the slot that has disappeared
			RebuildTree(!value && Selected.IsEmpty ? EmptySlot.ContainerOf(Selected.Id) : Selected.Id);
			Notify();
			return DrawAsync(++version);
		}

		/// <summary>Files on disk have changed: re-read them and keep the open view, the selection and the edits made here.</summary>
		public async Task ReloadAsync()
		{
			foreach(var opened in projects.ToList())
				await ReloadAsync(opened);
		}

		/// <summary>Returns false if the file cannot be read or has conflicting changes.</summary>
		private async Task<bool> ReloadAsync(OpenedProject opened)
		{
			SteticDocument fresh;
			string unreadable = opened.SteticFile + " could not be read: ";
			try {
				var current = opened.Document;
				fresh = await Task.Run(() => {
					var bytes = File.ReadAllBytes(opened.SteticFile);
					return bytes.SequenceEqual(current.SavedBytes()) ? current : SteticDocument.Parse(bytes);
				});
				if(current != opened.Document)
					return true;
			} catch(Exception ex) when(IsFileProblem(ex)) {
				// Keep showing the previous state: the file may have been half written
				Fail(unreadable + ex.Message);
				return false;
			}
			if(Error.StartsWith(unreadable))
				Fail("");
			if(fresh == opened.Document)
				return opened.Conflicts.Count == 0;
			var conflicts = opened.Document.TransferChangesTo(fresh);
			if(conflicts.Count > 0) {
				opened.Conflicts = conflicts;
				Changed(nameof(Conflicts));
				return false;
			}
			await UseAsync(opened, fresh);
			return true;
		}

		/// <summary>The view was changed both here and on disk: keep this version or take the other one.</summary>
		public async Task ResolveConflictsAsync(bool keepMine)
		{
			foreach(var opened in projects.Where(p => p.Conflicts.Count > 0).ToList()) {
				SteticDocument fresh;
				try {
					fresh = await Task.Run(() => SteticDocument.Load(opened.SteticFile));
				} catch(Exception ex) when(IsFileProblem(ex)) {
					Fail(opened.SteticFile + " could not be read: " + ex.Message);
					return;
				}
				foreach(var id in opened.Document.TransferChangesTo(fresh)) {
					if(keepMine && fresh.FindView(id) is SteticView view)
						view.Replace(opened.Document.FindView(id).Element.OuterXml);
					else
						opened.Editors.Remove(id);
				}
				await UseAsync(opened, fresh);
			}
		}

		private async Task UseAsync(OpenedProject opened, SteticDocument fresh)
		{
			opened.Conflicts = new string[0];
			// The history of views changed from outside no longer fits their markup
			foreach(var id in opened.Editors.Keys.ToList()) {
				var view = fresh.FindView(id);
				if(view == null || opened.Document.FindView(id)?.Element.OuterXml != view.Element.OuterXml)
					opened.Editors.Remove(id);
				else if(opened.Ready != null)
					opened.Editors[id] = new ViewEditor(opened.Editors[id], fresh, view, opened.Ready.Catalog, opened.Ready.Conventions);
			}
			opened.Document = fresh;
			changedFiles.RemoveAll(c => c.Item1 == opened);
			Changed(nameof(ChangedOnDisk));
			Error = "";
			Changed(nameof(Views));
			// The open view may have got a new name
			if(opened == project && CurrentView != null && document.FindView(CurrentView) == null && renamedViews.FirstOrDefault(r => r.Value == CurrentView && document.FindView(r.Key) != null).Key is string renamed)
				CurrentView = renamed;
			RenameTabs();
			if(opened == project && CurrentView != null && document.FindView(CurrentView) == null) {
				int index = tabs.IndexOf(CurrentTab);
				UpdateTabs();
				await LeaveViewAsync(index);
				return;
			}
			if(opened == project)
				RebuildTree(Selected?.Id);
			Notify();
			if(CurrentView != null)
				await RefreshAsync();
		}

		private void RebuildTree(string selected)
		{
			if(CurrentView == null)
				return;
			var collapsed = new HashSet<string>(Root?.All().Where(n => !n.IsExpanded).Select(n => n.Id) ?? new string[0]);
			Root = ElementNode.From(document.FindView(CurrentView).Element, showEmpty);
			ShowIcons();
			foreach(var node in Root.All())
				node.IsExpanded = !collapsed.Contains(node.Id);
			Selected = Root.All().FirstOrDefault(n => n.Id == selected) ?? Root.All().FirstOrDefault(n => BarItem.IsItem(selected) && n.Id == BarItem.BarOf(selected)) ?? Root;
		}

		/// <summary>Views of the libraries that look different from the built library the picture is made with.</summary>
		private IReadOnlyDictionary<string, string> ChangedViews(OpenedProject opened)
		{
			var result = new Dictionary<string, string>();
			foreach(var id in opened.Modified)
				if(opened.Document.FindView(id) is SteticView own)
					result[id] = own.Element.OuterXml;
			if(opened.Ready == null)
				return result;
			foreach(var other in projects.Where(p => p != opened)) {
				if(!opened.Ready.Built.TryGetValue(other.Info.AssemblyName, out var built))
					opened.Ready.Built[other.Info.AssemblyName] = built = opened.Ready.Catalog.BuiltMarkup(other.Info.AssemblyName);
				foreach(var view in other.Document.Views)
					if(view.IsModified || built != null && built.FindView(view.Id)?.Element.OuterXml != view.Element.OuterXml)
						result[view.Id] = view.Element.OuterXml;
			}
			return result;
		}

		private async Task RefreshAsync()
		{
			int current = ++version;
			await Task.WhenAll(DrawAsync(current), CheckCodeAsync(), LoadBaselineAsync(), Selected == null || Selected.IsEmpty || Selected.Item != null ? Task.CompletedTask : LoadDefaultsAsync(project, Selected.Type));
		}

		private async Task DrawAsync(int current)
		{
			IsBusy = true;
			Changed(nameof(IsBusy));
			var view = document.FindView(CurrentView);
			var opened = project;
			if(solution != null) {
				// The libraries of a solution are known only after they are loaded
				try {
					await ToolsAsync(opened);
				} catch(Exception ex) when(IsFileProblem(ex)) {
					// The picture is still useful, and WhenReady reports the error
				}
				if(current != version)
					return;
			}
			string source = SourceOf(view);
			var result = await renderer.RenderAsync(new RenderRequest {
				Libraries = opened.Ready?.Libraries ?? new string[0], ChangedViews = ChangedViews(opened), SteticFile = SteticFile, View = CurrentView, Markup = view.Element.OuterXml, Reveal = Selected?.Id ?? "", ShowHidden = showHidden, ShowEmpty = showEmpty
			}, () => current != version);
			if(result == null || current != version)
				return;
			IsBusy = false;
			Picture = result;
			pictureSource = source;
			Error = result.Error;
			Notify();
		}

		private int codeCheck;

		private async Task CheckCodeAsync()
		{
			// A new picture alone, for example after a click, must not drop the code that is being generated
			int check = ++codeCheck;
			CodeStatus = "Checking the code...";
			CodeDifferences = new string[0];
			// The code of another view must not be shown while the new one is being generated
			if(codeView != CurrentView)
				SetCodeText(CurrentView, "", null, "");
			Changed(nameof(CodeStatus));
			var view = document.FindView(CurrentView);
			var opened = project;
			string status;
			IReadOnlyList<string> differences = new string[0];
			try {
				var types = await ToolsAsync(opened);
				if(check != codeCheck || project != opened || CurrentView != view.Id)
					return;
				// The markup is read right here and not in the background, because it may be edited
				string code = ViewCodeGenerator.Generate(view.Element, types.Catalog).Code;
				bool modified = view.IsModified;
				string design = modified ? GenerateSaved(view, types.Catalog) : code;
				string file = CodeFile(opened, view.Id), saved = null;
				var compared = await Task.Run(() => {
					saved = File.Exists(file) ? File.ReadAllText(file) : null;
					return SteticProject.Compare(view.Id, file, code);
				});
				if(check == codeCheck && project == opened && CurrentView == view.Id)
					SetCodeText(view.Id, code, saved, design);
				differences = compared.Differences;
				status = compared.State == CodeState.Missing ? "There is no code file"
					: modified ? "Unsaved changes"
					: compared.State == CodeState.Same ? "The code matches the markup" : "Differences between the code and the markup: " + compared.Differences.Count;
			} catch(Exception ex) when(ex is GenerationException || IsFileProblem(ex)) {
				status = "The code cannot be checked: " + ex.Message;
				if(ex is GenerationException && check == codeCheck && project == opened && CurrentView == view.Id)
					SetCodeText(view.Id, "// The code cannot be generated: " + ex.Message, null, null);
			}
			if(check != codeCheck || project != opened || CurrentView != view.Id)
				return;
			CodeStatus = status;
			CodeDifferences = differences;
			Changed(nameof(CodeStatus));
			Changed(nameof(CodeDifferences));
		}

		/// <summary>Null if the saved markup has an error that the edits have already corrected.</summary>
		private static string GenerateSaved(SteticView view, TypeCatalog catalog)
		{
			try {
				return ViewCodeGenerator.Generate(view.SavedElement(), catalog).Code;
			} catch(GenerationException) {
				return null;
			}
		}

		/// <summary>The markup of the open view with unsaved edits, as it will be written to gui.stetic.</summary>
		public string MarkupText => CurrentView == null || document?.FindView(CurrentView) == null ? "" : "  " + document.FindView(CurrentView).Element.OuterXml;

		/// <summary>The number of the line of gui.stetic where the open view begins.</summary>
		public int MarkupLine => CurrentView != null && document?.FindView(CurrentView) is SteticView view ? document.FirstLineOf(view) : 1;

		/// <summary>The code generated from the current markup of the open view. Saving writes it to the code file.</summary>
		public string CodeText { get; private set; } = "";

		/// <summary>The markup of the open view on disk.</summary>
		public string SavedMarkupText => CurrentView == null || document?.FindView(CurrentView) == null ? null : "  " + document.FindView(CurrentView).SavedMarkup;

		/// <summary>The code file of the open view, null if there is none.</summary>
		public string SavedCodeText { get; private set; }

		/// <summary>Lines of code that differ only in indentation or in the numbers of the wN variables are the same: one new control renumbers all the following ones.</summary>
		public static string CodeLineKey(string line) => Regex.Replace(line.Trim(), @"\bw\d+\b", "w#");

		private void SetCodeText(string view, string text, string saved, string design)
		{
			codeView = view;
			if(CodeText == text && SavedCodeText == saved && savedDesignCode == design)
				return;
			CodeText = text;
			SavedCodeText = saved;
			savedDesignCode = design;
			Changed(nameof(CodeText));
		}

		/// <summary>The part of the markup or of the code where the selected element is described, null if there is none.</summary>
		public Tuple<int, int> FindSelected(string text, bool isCode)
		{
			if(Selected == null)
				return null;
			bool isAction = Selected.Item?.ActionName.Length > 0;
			string id = Regex.Escape(isAction ? Selected.Item.ActionName : Selected.Item != null ? BarItem.BarOf(Selected.Id) : Selected.IsEmpty ? EmptySlot.ContainerOf(Selected.Id) : Selected.Id);
			string pattern = !isCode ? "<" + (isAction ? "action" : "widget") + " [^>]*\\bid=\"" + id + "\"[^>]*>" : Selected == Root ? @"\bpartial class \w+" : @"\bthis\." + id + " = [^;]*;";
			var match = Regex.Match(text, pattern);
			return match.Success ? Tuple.Create(match.Index, match.Length) : null;
		}

		internal static string CodeFile(OpenedProject opened, string view) => Path.Combine(Path.GetDirectoryName(opened.SteticFile), view + ".cs");

		private Task<Tools> ResetLibraries(OpenedProject opened)
		{
			opened.Ready = null;
			opened.Defaults.Clear();
			var owner = solution;
			var loading = opened.Tools = Task.Run(() => {
				var types = OpenCatalog(opened.SteticFile, owner);
				// A separate copy of the markup: the main one may be edited meanwhile
				var copy = SteticDocument.Load(opened.SteticFile);
				var result = new Tools { Catalog = types, Conventions = new Conventions(copy, types), Libraries = owner?.FindLibraries(opened.SteticFile, copy, new List<string>()) };
				foreach(var view in copy.Views.Take(100)) {
					try {
						ViewCodeGenerator.Generate(view.Element, types);
					} catch(GenerationException) {
						// A failure of a particular view is reported by its own check
					}
				}
				return result;
			});
			WhenReady(opened, loading);
			return loading;
		}

		/// <summary>The libraries may be replaced with newer ones while they are being waited for.</summary>
		private async Task<Tools> ToolsAsync(OpenedProject opened)
		{
			while(true) {
				var loading = opened.Tools ?? ResetLibraries(opened);
				var loaded = await loading;
				if(loading == opened.Tools) {
					UseTools(opened, loaded);
					return loaded;
				}
			}
		}

		private async void WhenReady(OpenedProject opened, Task<Tools> loading)
		{
			try {
				var loaded = await loading;
				if(loading != opened.Tools)
					return;
				UseTools(opened, loaded);
				if(opened != project)
					return;
				Changed(nameof(Palette));
				UpdateDetails();
			} catch(Exception ex) when(IsFileProblem(ex)) {
				if(loading == opened.Tools)
					Fail("The libraries could not be read: " + ex.Message);
			}
		}

		private void UseTools(OpenedProject opened, Tools loaded)
		{
			if(opened.Ready == loaded)
				return;
			opened.Ready = loaded;
			foreach(var id in opened.Editors.Keys.ToList())
				opened.Editors[id] = new ViewEditor(opened.Editors[id], opened.Document, opened.Document.FindView(id), loaded.Catalog, loaded.Conventions);
			if(opened == project)
				ShowIcons();
		}

		private async Task LoadDefaultsAsync(OpenedProject opened, string type)
		{
			if(opened.Defaults.ContainsKey(type))
				return;
			if(solution != null) {
				try {
					await ToolsAsync(opened);
				} catch(Exception ex) when(IsFileProblem(ex)) {
					return;
				}
			}
			var result = await renderer.RenderAsync(new RenderRequest { SteticFile = opened.SteticFile, View = "", Describe = type, Libraries = opened.Ready?.Libraries ?? new string[0] });
			if(result.Error.Length > 0)
				return;
			opened.Defaults[type] = result.Defaults;
			if(opened == project && Selected?.Type == type)
				UpdateDetails();
		}

		#endregion

		#region Changes on disk

		private readonly SemaphoreSlim librariesGate = new SemaphoreSlim(1);
		private readonly List<Tuple<OpenedProject, string>> changedFiles = new List<Tuple<OpenedProject, string>>();
		private Task background = Task.CompletedTask;
		private volatile bool disposed;
		private bool polling, solutionChanged;
		private string seenFiles, pendingFiles, codeStamp;
		private Dictionary<OpenedProject, LibraryState> pendingLibraries = new Dictionary<OpenedProject, LibraryState>();
		private int failures;

		/// <summary>What another program has changed in the opened files, empty if nothing.</summary>
		public string ChangedOnDisk => changedFiles.Count == 0 ? "" : "Changed on disk by another program: " + string.Join(", ", changedFiles.Select(c => c.Item2)) + ". Reloading keeps your unsaved changes.";

		/// <summary>Views whose code depends on the new version of a library.</summary>
		public IReadOnlyList<ImpactItem> Impacts { get; private set; } = new ImpactItem[0];
		public string UpdatedLibraries { get; private set; } = "";

		/// <summary>Remembers the code of all views with the present libraries, to find out later what a new library changes.</summary>
		public Task RememberCodeAsync(LoadingProgress progress = null)
		{
			var owner = solution;
			var list = projects;
			var sources = list.Select(p => new { Project = p, Listed = SteticProject.ListedLibraries(p.SteticFile, p.Document).ToList(), Loading = p == project ? p.Tools : null, Count = p.Document.Views.Count }).ToList();
			return background = Task.Run(() => {
				librariesGate.Wait();
				try {
					foreach(var source in sources.OrderBy(s => s.Loading == null)) {
						if(disposed || list != projects)
							return;
						if(source.Project.Accepted != null) {
							progress?.Step(source.Count);
							continue;
						}
						// The open view goes first
						try {
							source.Loading?.Wait();
						} catch(AggregateException) {
							// Reported where the libraries are loaded
						}
						try {
							var state = new LibraryState(FindLibraries(owner, source.Project.SteticFile, source.Listed));
							var types = OpenCatalog(source.Project.SteticFile, owner);
							try {
								var entries = Snapshot(SteticDocument.Load(source.Project.SteticFile), types, progress);
								if(entries == null)
									return;
								source.Project.Current = new Dictionary<string, SnapshotEntry>(entries);
								source.Project.Accepted = entries;
								source.Project.Libraries = state;
							} finally {
								(types as IDisposable)?.Dispose();
							}
						} catch(Exception ex) when(IsFileProblem(ex)) {
							// The project will be compared after its libraries can be read
						}
					}
				} finally {
					librariesGate.Release();
				}
			});
		}

		private static List<string> FindLibraries(SteticSolution owner, string steticFile, List<string> listed) =>
			owner?.FindLibraries(steticFile, listed, new List<string>()) ?? SteticProject.FindLibraries(listed, new List<string>());

		private Dictionary<string, SnapshotEntry> Snapshot(SteticDocument source, TypeCatalog types, LoadingProgress progress)
		{
			var result = new Dictionary<string, SnapshotEntry>();
			foreach(var view in source.Views) {
				if(disposed)
					return null;
				result[view.Id] = SnapshotEntry.Create(view, types);
				progress?.Step();
			}
			return result;
		}

		private static string Stamp(IEnumerable<string> files) => string.Join("|", files.Select(f => File.GetLastWriteTimeUtc(f).Ticks));

		/// <summary>
		/// Looks for changes on disk. Files are compared by time and not watched, because an open watch would not let a build
		/// or git delete the folders. A change is handled when the next call finds the files in the same state, so that nothing is read half written.
		/// </summary>
		public async Task PollAsync()
		{
			if(polling || project == null)
				return;
			polling = true;
			try {
				var owner = solution;
				var list = projects;
				var files = (owner?.Files ?? new string[0]).Concat(SteticFiles).ToList();
				var listed = list.Where(p => p.Libraries != null).ToDictionary(p => p, p => SteticProject.ListedLibraries(p.SteticFile, p.Document).ToList());
				string codeFile = CurrentView == null ? null : CodeFile(project, CurrentView), stamp = null, code = null;
				var libraries = await Task.Run(() => {
					stamp = Stamp(files);
					code = codeFile == null ? null : codeFile + File.GetLastWriteTimeUtc(codeFile).Ticks;
					return listed.ToDictionary(p => p.Key, p => new LibraryState(FindLibraries(owner, p.Key.SteticFile, p.Value)));
				});
				if(list != projects || disposed)
					return;

				if(code != codeStamp) {
					bool sameFile = code != null && codeStamp?.StartsWith(codeFile) == true;
					codeStamp = code;
					if(sameFile && CurrentView != null && CodeFile(project, CurrentView) == codeFile)
						await CheckCodeAsync();
				}
				if(stamp != seenFiles && stamp == pendingFiles && await FindChangedFilesAsync())
					seenFiles = stamp;
				pendingFiles = stamp;

				var changed = libraries.Where(p => p.Key.Libraries != null && !p.Value.IsSameAs(p.Key.Libraries)).ToList();
				bool stable = changed.Count > 0 && changed.All(p => p.Value.HasAllOf(p.Key.Libraries) && pendingLibraries.TryGetValue(p.Key, out var before) && p.Value.IsSameAs(before));
				pendingLibraries = libraries;
				if(stable)
					await UpdateLibrariesAsync(false);
				await RefreshMarksAsync();
			} catch(Exception ex) when(IsFileProblem(ex)) {
				// The files are being replaced right now, the next call will see the result
			} finally {
				polling = false;
			}
		}

		/// <summary>Finds the files whose contents differ from what is open. Returns false if some of them cannot be read yet.</summary>
		private async Task<bool> FindChangedFilesAsync()
		{
			var owner = solution;
			var list = projects;
			bool complete = true, newSolution = false;
			var found = await Task.Run(() => {
				var result = new List<Tuple<OpenedProject, string>>();
				if(owner != null) {
					try {
						newSolution = SteticSolution.Load(owner.File).Fingerprint != owner.Fingerprint;
						if(newSolution)
							result.Add(Tuple.Create((OpenedProject)null, Path.GetFileName(owner.File) + " or its projects"));
					} catch(Exception ex) when(IsFileProblem(ex)) {
						complete = false;
					}
				}
				foreach(var opened in list) {
					try {
						if(!File.ReadAllBytes(opened.SteticFile).SequenceEqual(opened.Document.SavedBytes()))
							result.Add(Tuple.Create(opened, "gui.stetic of " + opened.Name));
					} catch(Exception ex) when(IsFileProblem(ex)) {
						// A project deleted together with its markup is a change of the solution
						complete &= newSolution;
					}
				}
				return result;
			});
			if(list != projects)
				return false;
			solutionChanged = newSolution;
			changedFiles.Clear();
			changedFiles.AddRange(found);
			Changed(nameof(ChangedOnDisk));
			return complete;
		}

		/// <summary>The offer is repeated only after the next change.</summary>
		public void IgnoreChangedFiles()
		{
			changedFiles.Clear();
			Changed(nameof(ChangedOnDisk));
		}

		/// <summary>Re-reads the files changed by another program. Unsaved edits are kept, and conflicts are shown separately.</summary>
		public async Task ReloadChangedFilesAsync()
		{
			if(solutionChanged && !await ReloadSolutionAsync())
				return;
			await ReloadAsync();
			// A file that could not be read stays in the list and in the error message
			changedFiles.RemoveAll(c => c.Item1 == null || c.Item1.Conflicts.Count > 0 || !Error.Contains(c.Item1.SteticFile));
			Changed(nameof(ChangedOnDisk));
		}

		private async Task<bool> ReloadSolutionAsync()
		{
			string file = solution.File;
			var old = projects;
			SteticSolution opened;
			List<OpenedProject> fresh;
			try {
				var known = old.ToDictionary(p => p.SteticFile, StringComparer.OrdinalIgnoreCase);
				opened = await Task.Run(() => SteticSolution.Load(file));
				fresh = await Task.Run(() => opened.Projects.Select(p => known.TryGetValue(p.SteticFile, out var same) ? same : new OpenedProject(p.SteticFile, p, SteticDocument.Load(p.SteticFile))).ToList());
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("The solution could not be read: " + ex.Message);
				return false;
			}
			if(old != projects)
				return false;
			var lost = old.Except(fresh).Where(p => p.Modified.Count > 0).ToList();
			if(lost.Count > 0) {
				Fail("The solution was not reloaded: it no longer has " + string.Join(", ", lost.Select(p => p.Name)) + ", where you have unsaved changes. Save or undo them first.");
				return false;
			}
			foreach(var item in fresh)
				item.Info = opened.FindProject(item.SteticFile);
			solution = opened;
			solutionChanged = false;
			projects = fresh;
			if(!fresh.Contains(project)) {
				version++;
				IsBusy = false;
				project = Biggest;
				CloseView();
			}
			// Tabs of projects that are gone are closed too
			UpdateTabs();
			ForgetClosed();
			var places = history.Where(h => fresh.Contains(h.Item1)).Reverse().ToList();
			history.Clear();
			foreach(var place in places)
				history.Push(place);
			projectsBeforeSearch = null;
			Error = "";
			Changed(nameof(SteticFile));
			Changed(nameof(Views));
			Notify();
			await UpdateLibrariesAsync(true);
			if(CurrentView == null && tabs.Count > 0)
				await ShowAsync(tabs[0]);
			return true;
		}

		/// <summary>Re-reads everything: the files, and the libraries even if they look the same.</summary>
		public async Task ReloadLibrariesAsync()
		{
			if(project == null)
				return;
			if(solution != null)
				await FindChangedFilesAsync();
			await ReloadChangedFilesAsync();
			await UpdateLibrariesAsync(true);
		}

		/// <summary>
		/// Replaces the libraries with their new builds and finds the views whose code depends on that. The old ones stay in use until
		/// the new ones are completely read. Returns false if they cannot be read yet.
		/// </summary>
		private async Task<bool> UpdateLibrariesAsync(bool force)
		{
			if(!force)
				return await UpdateLibrariesAsync(false, null);
			var progress = BeginLoading("Processing views", projects.Sum(p => p.Document.Views.Count), 0, 1);
			try {
				return await UpdateLibrariesAsync(true, progress);
			} finally {
				EndLoading(progress);
			}
		}

		private async Task<bool> UpdateLibrariesAsync(bool force, LoadingProgress progress)
		{
			await librariesGate.WaitAsync();
			try {
				var owner = solution;
				var list = projects;
				var sources = list.Select(p => new { Project = p, Listed = SteticProject.ListedLibraries(p.SteticFile, p.Document).ToList(), Bytes = p.Document.SavedBytes(), IsUsed = p.Tools != null || p == project, Old = p.Libraries }).ToList();
				// The code files belong to the saved markup, so unsaved edits are not compared with them
				var loaded = await Task.Run(() => {
					var result = new List<Tuple<OpenedProject, LibraryState, Tools, Dictionary<string, SnapshotEntry>, SteticDocument>>();
					foreach(var source in sources) {
						var libraries = FindLibraries(owner, source.Project.SteticFile, source.Listed);
						var state = new LibraryState(libraries);
						if(!force && (source.Old == null || state.IsSameAs(source.Old)))
							continue;
						var types = OpenCatalog(source.Project.SteticFile, owner);
						var copy = SteticDocument.Parse(source.Bytes);
						var entries = Snapshot(copy, types, progress);
						if(entries == null)
							return null;
						if(!source.IsUsed)
							(types as IDisposable)?.Dispose();
						result.Add(Tuple.Create(source.Project, state, source.IsUsed ? new Tools { Catalog = types, Conventions = new Conventions(copy, types), Libraries = owner == null ? null : libraries } : null, entries, copy));
					}
					return result;
				});
				if(loaded == null || list != projects)
					return false;
				failures = 0;
				if(Error.StartsWith("The libraries could not be read"))
					Error = "";
				var names = new HashSet<string>(UpdatedLibraries.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries));
				foreach(var item in loaded) {
					var opened = item.Item1;
					if(opened.Libraries != null)
						names.UnionWith(item.Item2.ChangedSince(opened.Libraries));
					var accepted = new Dictionary<string, SnapshotEntry>();
					foreach(var pair in item.Item4) {
						SnapshotEntry before = null;
						if(opened.Accepted?.TryGetValue(pair.Key, out before) == true && before.Markup != pair.Value.Markup)
							// The view has been saved since then, so its previous code is generated again with the previous libraries
							before = opened.Ready == null ? null : SnapshotEntry.Create(item.Item5.FindView(pair.Key), opened.Ready.Catalog);
						accepted[pair.Key] = before ?? pair.Value;
					}
					opened.Accepted = accepted;
					opened.Current = item.Item4;
					// Views saved while the libraries were being read
					opened.Stale.UnionWith(opened.Document.Views.Where(v => !opened.Current.TryGetValue(v.Id, out var entry) || entry.Markup != SnapshotEntry.MarkupKey(v.SavedMarkup)).Select(v => v.Id));
					opened.Libraries = item.Item2;
					opened.Defaults.Clear();
					if(item.Item3 != null) {
						opened.Tools = Task.FromResult(item.Item3);
						UseTools(opened, item.Item3);
					}
				}
				UpdatedLibraries = string.Join(", ", names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
				renderer.Restart();
			} catch(Exception ex) when(IsFileProblem(ex)) {
				// A build may still be writing the file
				if(force || ++failures == 5)
					Fail("The libraries could not be read: " + ex.Message);
				return false;
			} finally {
				librariesGate.Release();
			}
			foreach(var opened in projects)
				opened.Stale.UnionWith(opened.Modified);
			ShowImpacts();
			Changed(nameof(Palette));
			Notify();
			if(CurrentView != null)
				await RefreshAsync();
			// The libraries of the previous build are not needed any more
			ReleaseMemory();
			return true;
		}

		private void ShowImpacts()
		{
			var result = new List<ImpactItem>();
			foreach(var opened in projects.Where(p => p.Accepted != null))
				foreach(var pair in opened.Current)
					if(opened.Accepted.TryGetValue(pair.Key, out var before) && LibraryImpact.Between(before, pair.Value) is LibraryImpact impact)
						result.Add(new ImpactItem { Project = opened, Id = pair.Key, Impact = impact });
			Impacts = result.OrderBy(i => i.Impact.IsCodeChanged).ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToList();
			if(Impacts.Count == 0)
				UpdatedLibraries = "";
			Changed(nameof(Impacts));
		}

		/// <summary>Views whose code file does not match the saved markup, in all projects.</summary>
		public string MismatchSummary
		{
			get {
				int count = projects.Sum(p => p.Items.Count(i => i.IsMismatched));
				return project == null ? "" : projects.Any(p => p.Current == null) ? "Comparing the code with the markup..."
					: count == 0 ? "The code matches the markup in all views" : "The code differs from the markup: " + count + (count == 1 ? " view" : " views");
			}
		}

		/// <summary>The same number for the filter button.</summary>
		public string MismatchCount => project == null ? "(0)" : projects.Any(p => p.Current == null) ? "(...)" : "(" + projects.Sum(p => p.Items.Count(i => i.IsMismatched)) + ")";

		public bool HasMismatches => projects.Any(p => p.Items.Any(i => i.IsMismatched));

		private bool marking, markAgain;
		private string gitStamp;
		private Dictionary<string, GitState> gitStates = new Dictionary<string, GitState>();

		/// <summary>Reads the state of the code files in git and compares them with the markup. Only what has changed is read again.</summary>
		public async Task RefreshMarksAsync()
		{
			if(marking) {
				markAgain = true;
				return;
			}
			marking = true;
			try {
				do {
					markAgain = false;
					var list = projects;
					foreach(var opened in list.Where(p => p.Current != null && p.Stale.Count > 0).ToList())
						await RegenerateAsync(opened);
					var sources = list.Select(p => new { Project = p, Folder = Path.GetDirectoryName(p.SteticFile), Ids = p.Items.Select(i => i.Id).ToList(), Current = p.Current == null ? null : new Dictionary<string, SnapshotEntry>(p.Current), Old = p.Compared }).ToList();
					string oldStamp = gitStamp, stamp = null;
					var oldStates = gitStates;
					var progress = comparing;
					var result = await Task.Run(() => {
						var folders = sources.Select(s => s.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
						var files = folders.ToDictionary(f => f, f => new DirectoryInfo(f).GetFiles("*.cs").ToDictionary(i => i.Name, i => i.LastWriteTimeUtc.Ticks + " " + i.Length, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
						stamp = GitFiles.Stamp(folders) + "\n" + string.Join("\n", files.Select(f => f.Key + string.Join("|", f.Value.Select(v => v.Key + v.Value))));
						var states = stamp == oldStamp ? oldStates : GitFiles.Read(folders);
						var compared = sources.Select(s => s.Current == null ? s.Old : s.Ids.Where(s.Current.ContainsKey).AsParallel().Select(id => {
							files[s.Folder].TryGetValue(id + ".cs", out var file);
							var entry = s.Current[id];
							var known = s.Old.TryGetValue(id, out var old) && old.Item1 == file && old.Item2 == entry ? old
								: Tuple.Create(file, entry, Describe(Path.Combine(s.Folder, id + ".cs"), entry));
							progress?.Step();
							return Tuple.Create(id, known);
						}).ToDictionary(p => p.Item1, p => p.Item2)).ToList();
						return Tuple.Create(states, compared);
					});
					if(list != projects || disposed)
						continue;
					gitStamp = stamp;
					gitStates = result.Item1;
					var shown = filter == ViewMarks.None ? null : ViewItems;
					for(int i = 0; i < sources.Count; i++) {
						var opened = sources[i].Project;
						opened.Compared = result.Item2[i];
						foreach(var item in opened.Items) {
							gitStates.TryGetValue(Path.GetFullPath(CodeFile(opened, item.Id)), out var git);
							item.Mark(git, opened.Compared.TryGetValue(item.Id, out var compared) ? compared.Item3 : "");
						}
					}
					Changed(nameof(MismatchSummary));
					Changed(nameof(MismatchCount));
					Changed(nameof(HasMismatches));
					Changed(nameof(CanUpdateCurrent));
					if(shown != null && !shown.SequenceEqual(ViewItems))
						Changed(nameof(Views));
					// A commit or a checkout changes what the view is compared with
					if(stamp != oldStamp)
						await LoadBaselineAsync();
				} while(markAgain && !disposed);
			} catch(Exception ex) when(IsFileProblem(ex) || ex is AggregateException && IsFileProblem(ex.GetBaseException())) {
				// The files are being replaced right now, the next check will read them
			} finally {
				marking = false;
			}
		}

		/// <summary>Views with unsaved edits are left out: their code is written when they are saved.</summary>
		public static bool CanUpdateCode(ViewItem item) => item != null && item.IsMismatched && !item.IsModified;
		public bool CanUpdateCurrent => CanUpdateCode(CurrentItem);

		/// <summary>Compares the code files with the markup again and tells what writing them would change.</summary>
		public async Task<IReadOnlyList<CodeUpdate>> PrepareUpdatesAsync(IEnumerable<ViewItem> items)
		{
			// The marks may be a few seconds old
			while(marking)
				await Task.Delay(20);
			await RefreshMarksAsync();
			var updates = items.Where(i => projects.Contains(i.Project) && !i.IsModified && i.Project.Current != null && i.Project.Current.TryGetValue(i.Id, out var entry) && entry.Problem.Length == 0)
				.Select(i => new CodeUpdate { Project = i.Project, Id = i.Id, Entry = i.Project.Current[i.Id] }).ToList();
			return await CompareAsync(updates);
		}

		public Task<IReadOnlyList<CodeUpdate>> PrepareImpactUpdatesAsync() =>
			PrepareUpdatesAsync(Impacts.Where(i => i.CanUpdate).Select(i => i.Project.Items.FirstOrDefault(v => v.Id == i.Id)).Where(i => i != null).ToList());

		private async Task<IReadOnlyList<CodeUpdate>> CompareAsync(List<CodeUpdate> updates)
		{
			try {
				await Task.Run(() => {
					foreach(var update in updates) {
						string file = CodeFile(update.Project, update.Id);
						if(!File.Exists(file)) {
							update.Differences = new[] { "+the code file" };
							continue;
						}
						update.Compare(File.ReadAllText(file));
					}
				});
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("The code could not be compared: " + ex.Message);
				return new CodeUpdate[0];
			}
			return updates.Where(u => u.Differences.Count > 0).ToList();
		}

		/// <summary>Writes the prepared code. The markup does not change.</summary>
		public async Task<bool> UpdateCodeAsync(IEnumerable<CodeUpdate> updates)
		{
			try {
				foreach(var update in updates) {
					var opened = update.Project;
					// The view may have been edited or reloaded while the question was open
					if(!projects.Contains(opened) || opened.Modified.Contains(update.Id) || !opened.Current.TryGetValue(update.Id, out var entry) || entry != update.Entry)
						continue;
					SteticProject.Write(Path.GetDirectoryName(opened.SteticFile), SteticProject.Compare(update.Id, CodeFile(opened, update.Id), entry.Code));
					opened.Accepted[update.Id] = entry;
				}
				Fail("");
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("The code was not updated: " + ex.Message);
				return false;
			} finally {
				ShowImpacts();
			}
			while(marking)
				await Task.Delay(20);
			await RefreshMarksAsync();
			if(CurrentView != null)
				await CheckCodeAsync();
			return true;
		}

		/// <summary>
		/// Handlers and elements that saving would remove from the code although the edits have nothing to do with them:
		/// they were missing in the markup before.
		/// </summary>
		public async Task<IReadOnlyList<CodeUpdate>> FindLossesOnSaveAsync(ViewItem view = null)
		{
			var result = new List<CodeUpdate>();
			foreach(var opened in projects.Where(p => p.Modified.Any(id => IsSaved(p, id, view))).ToList()) {
				try {
					var types = (await ToolsAsync(opened)).Catalog;
					var saved = SteticDocument.Parse(opened.Document.SavedBytes());
					foreach(var id in opened.Modified.Where(id => IsSaved(opened, id, view))) {
						SteticView before = saved.FindView(id), now = opened.Document.FindView(id);
						if(before == null || now == null || !File.Exists(CodeFile(opened, id)))
							continue;
						string code = File.ReadAllText(CodeFile(opened, id));
						// Asked before the first edit
						if(opened.Agreed.TryGetValue(id, out var agreed) && agreed == code)
							continue;
						SnapshotEntry old = SnapshotEntry.Create(before, types), fresh = SnapshotEntry.Create(now, types);
						if(old.Problem.Length > 0 || fresh.Problem.Length > 0)
							continue;
						var update = new CodeUpdate { Project = opened, Id = id, Entry = fresh };
						update.Compare(code);
						update.Losses = update.Losses.Intersect(CodeLosses.Find(code, old.Code)).ToList();
						if(update.Losses.Count > 0)
							result.Add(update);
					}
				} catch(Exception ex) when(IsFileProblem(ex)) {
					// Saving reports it
				}
			}
			return result;
		}

		private static string Describe(string file, SnapshotEntry entry)
		{
			if(entry.Problem.Length > 0)
				return "The code cannot be generated: " + entry.Problem;
			var check = SteticProject.Compare("", file, entry.Code);
			return check.State == CodeState.Missing ? "There is no code file" : check.State == CodeState.Same ? "" : "Differences between the code and the markup: " + check.Differences.Count;
		}

		/// <summary>Generates the code of the views whose saved markup has changed. Unsaved edits wait until they are saved or undone.</summary>
		private async Task RegenerateAsync(OpenedProject opened)
		{
			var types = (await ToolsAsync(opened)).Catalog;
			foreach(var id in opened.Stale.Except(opened.Modified).ToList()) {
				opened.Stale.Remove(id);
				var view = opened.Document.FindView(id);
				if(view == null || opened.Current.TryGetValue(id, out var entry) && entry.Markup == SnapshotEntry.MarkupKey(view.Element.OuterXml))
					continue;
				opened.Accepted[id] = opened.Current[id] = SnapshotEntry.Create(view, types);
			}
		}

		public Task ShowAsync(ImpactItem item) => projects.Contains(item.Project) && item.Project.Document.FindView(item.Id) != null ? ShowAsync(item.Project, item.Id) : Task.CompletedTask;

		public void DismissImpacts()
		{
			foreach(var item in Impacts)
				item.Project.Accepted[item.Id] = item.Project.Current[item.Id];
			ShowImpacts();
		}

		/// <summary>Writes the code of the affected views. Views with unsaved edits are written when they are saved.</summary>
		public async Task<bool> UpdateImpactsAsync()
		{
			try {
				foreach(var item in Impacts.Where(i => i.CanUpdate).ToList()) {
					var opened = item.Project;
					var entry = opened.Current[item.Id];
					// The markup may have been reloaded from disk since the comparison
					if(opened.Document.FindView(item.Id) is SteticView view && SnapshotEntry.MarkupKey(view.Element.OuterXml) != entry.Markup)
						entry = opened.Current[item.Id] = SnapshotEntry.Create(view, (await ToolsAsync(opened)).Catalog);
					if(entry.Problem.Length > 0)
						continue;
					SteticProject.Write(Path.GetDirectoryName(opened.SteticFile), SteticProject.Compare(item.Id, CodeFile(opened, item.Id), entry.Code));
					opened.Accepted[item.Id] = entry;
				}
				Fail("");
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("The code was not updated: " + ex.Message);
				return false;
			} finally {
				ShowImpacts();
			}
			await RefreshMarksAsync();
			if(CurrentView != null)
				await CheckCodeAsync();
			return true;
		}

		#endregion

		#region Editing

		private bool asking;

		/// <summary>
		/// Asks the user before the first edit of a view whose code file differs from the markup, because saving replaces that code.
		/// Without it the edits are made at once.
		/// </summary>
		public Func<CodeUpdate, bool> ConfirmReplacing { get; set; }

		/// <summary>What saving an edit of the view would replace in its code file, null if there is nothing to ask about.</summary>
		private static CodeUpdate FindReplaced(OpenedProject opened, SteticView view, Tools tools, out string code)
		{
			code = null;
			string file = CodeFile(opened, view.Id);
			if(view.IsModified || opened.PendingCode.Contains(view.Id) || !File.Exists(file))
				return null;
			code = File.ReadAllText(file);
			if(opened.Agreed.TryGetValue(view.Id, out var agreed) && agreed == code)
				return null;
			var entry = SnapshotEntry.Create(view, tools.Catalog);
			if(entry.Problem.Length > 0)
				return null;
			var update = new CodeUpdate { Project = opened, Id = view.Id, Entry = entry };
			update.Compare(code);
			return update.Differences.Count == 0 ? null : update;
		}

		/// <summary>Applies an edit to the open view. The edit may be run twice if the user has to be asked. Returns false if the edit is not possible; Error holds the reason.</summary>
		public async Task<bool> EditAsync(Func<ViewEditor, string> edit)
		{
			// The question takes the focus from the input field, which must not commit its value once more
			if(CurrentView == null || asking)
				return false;
			string view = CurrentView, selected = Selected.Id;
			var opened = project;
			Tools current;
			try {
				current = await ToolsAsync(opened);
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("Editing is not possible, the libraries could not be read: " + ex.Message);
				return false;
			}
			if(opened != project || view != CurrentView)
				return false;
			if(!opened.Editors.TryGetValue(view, out var editor))
				opened.Editors[view] = editor = new ViewEditor(document, document.FindView(view), current.Catalog, current.Conventions);
			string before = document.FindView(view).Element.OuterXml, code = null;
			CodeUpdate replaced = null;
			try {
				replaced = ConfirmReplacing == null ? null : FindReplaced(opened, document.FindView(view), current, out code);
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("The code file could not be read: " + ex.Message);
				UpdateDetails();
				return false;
			}
			editor.IsHeld = replaced != null;
			try {
				selected = edit(editor) ?? selected;
			} catch(EditHeldException) {
				bool agreed;
				asking = true;
				try {
					agreed = ConfirmReplacing(replaced);
				} finally {
					asking = false;
				}
				if(!agreed || opened != project || view != CurrentView) {
					ShowUnchanged();
					return false;
				}
				opened.Agreed[view] = code;
				// Files and libraries may have been read again while the question was open
				return await EditAsync(edit);
			} catch(EditException ex) {
				Fail(ex.Message);
				ShowUnchanged();
				return false;
			}
			Error = "";
			if(document.FindView(view).Element.OuterXml != before) {
				RebuildTree(selected);
				Notify();
				await RefreshAsync();
			} else {
				Changed(nameof(Error));
				UpdateDetails();
			}
			return true;
		}

		/// <summary>Returns the input fields to their previous values after an edit that was not made.</summary>
		private void ShowUnchanged()
		{
			// Taking an edit back replaces the elements of the markup, and the tree still has the edited ones
			if(Root != null && document?.FindView(CurrentView) is SteticView view && view.Element != Root.Markup) {
				RebuildTree(Selected.Id);
				Notify();
			}
			UpdateDetails();
		}

		public Task<bool> UndoAsync() => EditAsync(e => {
			e.Undo();
			return null;
		});

		public Task<bool> RedoAsync() => EditAsync(e => {
			e.Redo();
			return null;
		});

		public Task<bool> DeleteAsync()
		{
			var parent = Root?.All().FirstOrDefault(n => n.Children.Contains(Selected));
			string id = Selected?.Id;
			// The neighbour takes the place of a deleted button
			string next = Selected?.Item == null ? parent?.Id : parent.Children.Count == 1 ? parent.Id : parent.Id + "#" + Math.Min(Selected.Item.Index, parent.Children.Count - 2);
			return EditAsync(e => {
				e.Delete(id);
				return next;
			});
		}

		/// <summary>Adds a button or a separator after the selected item or to the end of the selected toolbar.</summary>
		/// <summary>The selection is a menu bar or one of its items.</summary>
		public bool IsMenuSelected => CanAddToBar && Root.All().FirstOrDefault(n => n.Id == (Selected.Item != null ? BarItem.BarOf(Selected.Id) : Selected.IsNewButton ? EmptySlot.ContainerOf(Selected.Id) : Selected.Id)) is ElementNode bar && BarItem.IsMenuBar(bar.Markup);

		/// <summary>The groups whose actions can be put on the selected bar or menu.</summary>
		public IReadOnlyList<ViewEditor.ActionGroup> SelectedActionGroups =>
			!CanAddToBar || CurrentView == null || ready == null ? new ViewEditor.ActionGroup[0]
				: (project.Editors.TryGetValue(CurrentView, out var editor) ? editor : new ViewEditor(document, document.FindView(CurrentView), ready.Catalog, ready.Conventions)).ActionGroups();

		private readonly PreviewProcess preview = new PreviewProcess();

		public bool IsPreviewShown => preview.IsShown;

		/// <summary>Shows the open view with its unsaved changes as a window with made up data. One window at a time.</summary>
		public async Task PreviewAsync(string set, int left = int.MinValue)
		{
			var request = PreviewRequest(set);
			if(request == null)
				return;
			request.PreviewLeft = left;
			string problem = await Task.Run(() => preview.Show(renderer.Executable, request));
			if(problem.Length > 0)
				Fail(problem);
		}

		/// <summary>Null if no view is open.</summary>
		public RenderRequest PreviewRequest(string set)
		{
			var view = CurrentView == null ? null : document.FindView(CurrentView);
			return view == null ? null : new RenderRequest {
				Libraries = project.Ready?.Libraries ?? new string[0], ChangedViews = ChangedViews(project), SteticFile = SteticFile, View = CurrentView, Markup = view.Element.OuterXml, Preview = set
			};
		}

		/// <summary>A new item at the end of the submenu, which becomes selected.</summary>
		public Task<bool> AddToMenuAsync(string parent) => EditAsync(e => e.AddBarItem(parent, false, true));

		public Task<bool> AddToBarAsync(bool isSeparator, bool inside, string action = null)
		{
			string id = Selected.IsNewButton ? EmptySlot.ContainerOf(Selected.Id) : Selected.Id;
			return EditAsync(e => e.AddBarItem(id, isSeparator, inside, action));
		}

		public Task<bool> AddToBarAsync(bool isSeparator)
		{
			if(!CanAddToBar)
				return Task.FromResult(false);
			string id = Selected.Id;
			return EditAsync(e => e.AddBarItem(id, isSeparator));
		}

		/// <summary>An edit made in a row of the property editor.</summary>
		private Task<bool> TranslateAsync(DetailRow row, bool translated)
		{
			string id = Selected.Id;
			return EditAsync(e => {
				e.SetTranslated(id, row.Entry.Name, translated);
				return null;
			});
		}

		public Task<bool> CommitAsync(DetailRow row, string value)
		{
			string id = Selected.Id, name = row.Entry.Name;
			bool reset = value.Length == 0;
			return EditAsync(e => {
				switch(row.Entry.Group) {
					case PropertyGroup.Element when name == "DesignWidth" || name == "DesignHeight":
						if(!int.TryParse(value, out int side))
							throw new EditException("The design size must be a whole number");
						e.Resize(name == "DesignWidth" ? side : (int?)null, name == "DesignHeight" ? side : (int?)null);
						break;
					case PropertyGroup.Element when name == "ActionGroup":
						e.SetActionGroup(id, value);
						break;
					case PropertyGroup.Element:
						e.Rename(id, value);
						return BarItem.IsItem(id) ? id : value;
					case PropertyGroup.Property when reset:
						e.ResetProperty(id, name);
						break;
					case PropertyGroup.Property:
						e.SetProperty(id, name, value, value == row.Entry.Default);
						break;
					case PropertyGroup.Packing when reset:
						e.ResetPacking(id, name);
						break;
					case PropertyGroup.Packing:
						e.SetPacking(id, name, value);
						break;
					default:
						e.SetSignal(id, name, value);
						break;
				}
				return null;
			});
		}

		/// <summary>Pictures of the stock icons and of the project icons by name.</summary>
		public async Task<IReadOnlyDictionary<string, byte[]>> StockIconsAsync(string size)
		{
			var result = await renderer.RenderAsync(new RenderRequest { SteticFile = SteticFile, View = "", IconSize = size, Libraries = ready?.Libraries ?? new string[0] });
			if(result.Error.Length > 0)
				throw new EditException(result.Error);
			return result.Icons;
		}

		/// <summary>The project folder that most icons of the markup come from.</summary>
		public string UsualImageFolder(ProjectResources resources)
		{
			var folders = resources.Images.GroupBy(i => i.Value).ToDictionary(g => g.Key, g => g.First().Folder);
			return document.Xml.SelectNodes("/stetic-interface/widget//property[starts-with(., 'resource:')]").OfType<XmlElement>()
				.Where(p => folders.ContainsKey(p.InnerText)).GroupBy(p => folders[p.InnerText]).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "icons";
		}

		/// <summary>The size the view gets when its edges are dragged by this many pixels.</summary>
		public Size ResizedBy(double x, double y)
		{
			double Side(double size, double change, int min) => change == 0 ? size : Math.Round(Math.Min(ViewEditor.MaxDesignSize, Math.Max(Math.Max(1, min), size + change)));
			return new Size(Side(Picture.Width, x, Picture.MinWidth), Side(Picture.Height, y, Picture.MinHeight));
		}

		/// <summary>Resizes the view. A side that looks the same keeps its value in the markup.</summary>
		public Task<bool> ResizeAsync(Size size)
		{
			int? width = (int)size.Width == Picture.Width ? (int?)null : (int)size.Width, height = (int)size.Height == Picture.Height ? (int?)null : (int)size.Height;
			return width == null && height == null ? Task.FromResult(true) : EditAsync(e => {
				e.Resize(width, height);
				return null;
			});
		}

		/// <summary>Where an element dropped over a point of the picture will go. Items of toolbars go only to toolbars.</summary>
		public Tuple<string, Place> DropTarget(double x, double y, bool isItem = false)
		{
			var id = Picture?.ElementAt(x, y);
			var node = Root?.All().FirstOrDefault(n => n.Id == id);
			if(node == null || ready == null)
				return null;
			var toolbar = node.Item != null ? Root.All().First(n => n.Id == BarItem.BarOf(node.Id)) : node.IsNewButton ? Root.All().First(n => n.Children.Contains(node)) : BarItem.IsBar(node.Markup) ? node : null;
			if(isItem && toolbar == null)
				return null;
			if(toolbar != null && !isItem) {
				// Controls can be put next to a toolbar at its edges, inside it they are refused with an explanation
				var bar = Picture.Elements.First(e => e.Id == toolbar.Id);
				bool inRow = IsInRow(toolbar.Id);
				double offset = inRow ? x - bar.X : y - bar.Y, size = inRow ? bar.Width : bar.Height, edge = Math.Min(8, size / 4);
				return Tuple.Create(toolbar.Id, toolbar == Root ? Place.Inside : offset < edge ? Place.Before : offset >= size - edge ? Place.After : Place.Inside);
			}
			if(node.IsEmpty || node == toolbar)
				return Tuple.Create(id, Place.Inside);
			var editor = new ViewEditor(document, document.FindView(CurrentView), ready.Catalog, ready.Conventions);
			if(node.Item == null && (node == Root || editor.Accepts(node.Markup)))
				return Tuple.Create(id, Place.Inside);
			var bounds = Picture.Elements.First(e => e.Id == id);
			bool first = IsInRow(id) ? x < bounds.X + bounds.Width / 2.0 : y < bounds.Y + bounds.Height / 2.0;
			return Tuple.Create(id, first ? Place.Before : Place.After);
		}

		/// <summary>The siblings of the element are to its left and right, not above and below.</summary>
		public bool IsInRow(string id)
		{
			var parent = Root?.All().FirstOrDefault(n => n.Children.Any(c => c.Id == id));
			if(BarItem.IsItem(id))
				return parent?.Markup.Value("Orientation") != "Vertical";
			return parent != null && ready != null && (ready.Catalog.Is(parent.Type, "Gtk.HBox") || ready.Catalog.Is(parent.Type, "Gtk.HButtonBox"));
		}

		/// <summary>The selection is inside a box, so an empty slot can be added next to it.</summary>
		public bool IsSelectedInBox
		{
			get {
				var parent = Root?.All().FirstOrDefault(n => n.Children.Contains(Selected));
				return parent != null && ready != null && (ready.Catalog.Is(parent.Type, "Gtk.Box") || ready.Catalog.Is(parent.Type, "Gtk.Notebook"));
			}
		}

		/// <summary>The cell of the selected element if it is in a table: table, row, column.</summary>
		public Tuple<string, int, int> SelectedCell
		{
			get {
				var parent = Root?.All().FirstOrDefault(n => n.Children.Contains(Selected));
				if(parent == null || ready == null || !ready.Catalog.Is(parent.Type, "Gtk.Table"))
					return null;
				if(Selected.IsEmpty) {
					var slot = EmptySlot.Of(parent.Markup).First(s => s.Id == Selected.Id);
					return Tuple.Create(parent.Id, slot.Row, slot.Column);
				}
				var packing = (Selected.Markup.ParentNode as XmlElement)?["packing"];
				int Number(string name) => int.TryParse(packing?.Value(name), out int value) ? value : 0;
				return Tuple.Create(parent.Id, Number("TopAttach"), Number("LeftAttach"));
			}
		}

		private void UpdateDetails()
		{
			var entries = new List<PropertyEntry>();
			if(Selected?.IsEmpty == true) {
				entries.Add(new PropertyEntry { Name = "Empty slot", Value = Selected.Caption, IsReadOnly = true, IsSet = true });
				entries.Add(new PropertyEntry { Name = "Container", Value = EmptySlot.ContainerOf(Selected.Id), IsReadOnly = true, IsSet = true });
			} else if(Selected?.Item != null) {
				entries.AddRange(PropertyList.Describe(Selected.Item).Where(e => showAll || e.IsUsual));
			} else if(Selected != null && ready != null) {
				project.Defaults.TryGetValue(Selected.Type, out var known);
				entries.AddRange(PropertyList.Describe(Selected.Markup, Selected == Root, ready.Catalog, ready.Conventions, known).Where(e => showAll || e.IsUsual));
			} else if(Selected != null) {
				entries.Add(new PropertyEntry { Name = "Name", Value = Selected.Id, IsReadOnly = true, IsSet = true });
				entries.Add(new PropertyEntry { Name = "Class", Value = Selected.Type, IsReadOnly = true, IsSet = true });
			}
			// Rows are updated in place so that the scroll position and the input field are kept
			if(entries.Count == Details.Count && entries.Zip(Details, (e, r) => r.IsSameAs(e)).All(same => same)) {
				for(int i = 0; i < entries.Count; i++)
					Details[i].Update(entries[i]);
			} else {
				Details = entries.Select(e => new DetailRow(e, CommitAsync) { translate = TranslateAsync }).ToList();
				Changed(nameof(Details));
			}
			MarkHandlers();
		}

		#endregion

		#region New views

		/// <summary>The opened projects by name, in the order of the list of views.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> SteticProjects => projects.OrderBy(p => p != Biggest).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new KeyValuePair<string, string>(p.Name, p.SteticFile)).ToList();
		public string SteticFileOf(PaletteGroup group) => projects.FirstOrDefault(p => p.Group == group)?.SteticFile;
		public SteticDocument DocumentOf(string steticFile) => projects.First(p => p.SteticFile == steticFile).Document;

		/// <summary>
		/// Creates a view on disk at once and opens it. Unsaved edits of other views stay unsaved. Throws an exception if nothing has been created.
		/// </summary>
		public async Task CreateViewAsync(string steticFile, NewView view)
		{
			var opened = projects.First(p => p.SteticFile == steticFile);
			if(!await CreateAsync(opened, view))
				return;
			// The new view must be seen in the list
			if(!Matches(view.Id, search))
				Search = "";
			Filter = ViewMarks.None;
			await ShowAsync(opened, view.Id);
			await RefreshMarksAsync();
		}

		/// <summary>Returns false if the view has been created, but the project could not be read again.</summary>
		private async Task<bool> CreateAsync(OpenedProject opened, NewView view)
		{
			var types = (await ToolsAsync(opened)).Catalog;
			string code;
			await writing.WaitAsync();
			try {
				var creating = Task.Run(() => view.Create(types));
				creation = creating;
				code = await creating;
			} finally {
				writing.Release();
			}
			if(!projects.Contains(opened) || !await ReloadAsync(opened))
				return false;
			var created = opened.Document.FindView(view.Id);
			if(created == null)
				return false;
			if(opened.Accepted != null)
				opened.Accepted[view.Id] = opened.Current[view.Id] = new SnapshotEntry(created.SavedMarkup, code, null);
			return true;
		}

		#endregion

		#region Saving

		/// <summary>
		/// Writes the markup and the code of the changed views. The code is always regenerated from the markup. New names of elements are also written
		/// into the code of the user if the found changes are given. If a view is given, only this one is written and the others stay unsaved.
		/// </summary>
		public async Task<bool> SaveAsync(IReadOnlyList<MemberChanges> renames = null, ViewItem view = null)
		{
			saving++;
			try {
				await writing.WaitAsync();
				try {
					return await WriteAsync(renames ?? new MemberChanges[0], view);
				} finally {
					writing.Release();
				}
			} finally {
				saving--;
			}
		}

		/// <summary>Without a chosen view all are saved.</summary>
		private static bool IsSaved(OpenedProject opened, string id, ViewItem chosen) => chosen == null || opened == chosen.Project && id == chosen.Id;

		private async Task<bool> WriteAsync(IReadOnlyList<MemberChanges> renames, ViewItem chosen)
		{
			// The files may have changed before the notification arrives
			var changed = projects.Where(p => p.Modified.Any(id => IsSaved(p, id, chosen))).ToList();
			if(changed.Count == 0)
				return true;
			foreach(var opened in changed)
				if(!await ReloadAsync(opened))
					return false;
			var undo = new Stack<Action>();
			try {
				// All code is generated before the first write: an error in one view will not leave the projects half saved
				var ready = new List<Tuple<OpenedProject, List<ViewCheck>>>();
				foreach(var opened in changed) {
					var types = (await ToolsAsync(opened)).Catalog;
					opened.UpdateModified();
					var checks = opened.Modified.Where(id => IsSaved(opened, id, chosen) && opened.Document.FindView(id) != null)
						.Select(id => SteticProject.Compare(id, CodeFile(opened, id), ViewCodeGenerator.Generate(opened.Document.FindView(id).Element, types).Code)).ToList();
					// The shared file depends on all views, and the unsaved ones must not get into it
					var written = chosen == null ? opened.Document : SteticDocument.Parse(opened.Document.ToBytes(chosen.Id));
					string shared = SharedCodeGenerator.Generate(written, types.Settings);
					var sharedCheck = SteticProject.Compare(SteticProject.SharedFile, CodeFile(opened, Path.GetFileNameWithoutExtension(SteticProject.SharedFile)), shared);
					// The shared file may have differed before, and that has nothing to do with these edits
					if(sharedCheck.State == CodeState.Missing || opened.PendingCode.Count > 0 || SharedCodeGenerator.Generate(SteticDocument.Parse(opened.Document.SavedBytes()), types.Settings) != shared)
						checks.Add(sharedCheck);
					// The designer does not edit shared groups of actions, so only a missing or an interrupted file is written
					foreach(var group in opened.Document.SharedGroups) {
						string name = group.GetAttribute("name");
						var check = SteticProject.Compare(name, CodeFile(opened, name), ViewCodeGenerator.Generate(group, types).Code);
						if(check.State == CodeState.Missing || opened.PendingCode.Contains(name))
							checks.Add(check);
					}
					ready.Add(Tuple.Create(opened, checks));
				}
				CheckActual(renames);
				foreach(var rename in renames)
					undo.Push(rename.Changes.Write());
				var notices = new List<string>();
				foreach(var item in ready)
					await WriteHandlersAsync(item.Item1, item.Item1.Modified.Where(id => IsSaved(item.Item1, id, chosen)).ToList(), item.Item1.Ready.Catalog, undo, notices);
				SetNotice(notices);
				foreach(var item in ready) {
					var opened = item.Item1;
					if(opened.Ready != null)
						SteticProject.ListUsedLibraries(opened.SteticFile, opened.Document, opened.Ready.Catalog, chosen?.Id);
					opened.Document.Save(opened.SteticFile, chosen?.Id);
					foreach(var id in opened.Modified.Where(id => IsSaved(opened, id, chosen) && opened.Editors.ContainsKey(id)))
						opened.Editors[id].MarkSaved();
					// From now on the new names are in the markup
					undo.Clear();
					if(chosen == null)
						opened.PendingCode.Clear();
					opened.PendingCode.UnionWith(item.Item2.Select(c => c.Id));
					foreach(var check in item.Item2) {
						if(opened.Accepted != null && opened.Document.FindView(check.Id) != null)
							opened.Accepted[check.Id] = opened.Current[check.Id] = new SnapshotEntry(opened.Document.FindView(check.Id).Element.OuterXml, check.Code, null);
						SteticProject.Write(Path.GetDirectoryName(opened.SteticFile), check);
						opened.PendingCode.Remove(check.Id);
						opened.Agreed.Remove(check.Id);
					}
				}
				Error = "";
			} catch(Exception ex) when(ex is GenerationException || ex is EditException || IsFileProblem(ex)) {
				while(undo.Count > 0)
					undo.Pop()();
				Fail("Not saved: " + ex.Message);
				NotifyState();
				return false;
			}
			NotifyState();
			ShowImpacts();
			await RefreshMarksAsync();
			if(CurrentView != null)
				await CheckCodeAsync();
			return true;
		}

		#endregion

		public ElementBounds? SelectionBounds
		{
			get {
				if(Picture == null || Selected == null || Picture.Elements.All(e => e.Id != Selected.Id))
					return null;
				return Picture.Elements.First(e => e.Id == Selected.Id);
			}
		}

		private static bool IsFileProblem(Exception ex) => ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidDataException || ex is BadImageFormatException;

		/// <summary>Shows an unexpected error of the window.</summary>
		public void Report(string message) => Fail(message);

		private void Fail(string message)
		{
			Error = message;
			Changed(nameof(Error));
		}

		private void Notify()
		{
			UpdateDetails();
			foreach(var name in new[] { nameof(CurrentView), nameof(Root), nameof(Selected), nameof(CanEditSelected), nameof(Picture), nameof(SelectionBounds), nameof(Problems), nameof(IsBusy), nameof(CodeStatus), nameof(CodeDifferences) })
				Changed(name);
			NotifyState();
		}

		private void NotifyState()
		{
			var shown = filter.HasFlag(ViewMarks.Unsaved) ? ViewItems : null;
			foreach(var opened in projects)
				opened.UpdateModified();
			UpdateTabs();
			if(shown != null && !shown.SequenceEqual(ViewItems))
				Changed(nameof(Views));
			UpdateAgentViews();
			foreach(var name in new[] { nameof(Error), nameof(Conflicts), nameof(ModifiedViews), nameof(IsModified), nameof(UnsavedProjects), nameof(CanUndo), nameof(CanRedo), nameof(CanGoBack), nameof(CanOpenControl), nameof(CanUpdateCurrent) })
				Changed(name);
		}

		private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

		public void Dispose()
		{
			disposed = true;
			renderer.Dispose();
			preview.Dispose();
			// The files of a new view are written all or none
			((IAsyncResult)creation).AsyncWaitHandle.WaitOne(10000);
			// It never needs this thread and stops at the next view
			background.Wait(10000);
		}
	}
}

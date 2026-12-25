using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml;
using SteticDesigner.Core;

namespace SteticDesigner.App
{
	public sealed class ElementNode
	{
		public string Id { get; set; }
		public string Type { get; set; }
		public bool IsHidden { get; set; }
		public bool IsExpanded { get; set; } = true;
		public XmlElement Markup { get; set; }
		public List<ElementNode> Children { get; } = new List<ElementNode>();
		public bool IsEmpty => EmptySlot.IsSlot(Id);
		public string Caption { get; private set; }
		public string ShortType => IsEmpty ? "" : Type.Substring(Type.LastIndexOf('.') + 1);

		public static ElementNode From(XmlElement widget, bool showEmpty)
		{
			var node = new ElementNode { Id = widget.Id(), Caption = widget.Id(), Type = widget.Class(), Markup = widget, IsHidden = widget.Value("Visible") == "False" };
			var empty = showEmpty ? EmptySlot.Of(widget) : new EmptySlot[0];
			foreach(var child in widget.Elements("child")) {
				if(child["widget"] != null)
					node.Children.Add(From(child["widget"], showEmpty));
				else if(empty.FirstOrDefault(s => s.Child == child) is EmptySlot slot)
					node.Children.Add(Empty(slot));
			}
			node.Children.AddRange(empty.Where(s => s.Child == null).Select(Empty));
			return node;
		}

		private static ElementNode Empty(EmptySlot slot) => new ElementNode {
			Id = slot.Id, Type = "", Caption = slot.IsCell ? $"пусто: строка {slot.Row + 1}, столбец {slot.Column + 1}" : "пусто"
		};

		public IEnumerable<ElementNode> All() => new[] { this }.Concat(Children.SelectMany(c => c.All()));
	}

	/// <summary>Строка редактора свойств.</summary>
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
		public string Name => Entry.Name == "DesignSize" ? "Размер макета" : Entry.Name;
		public bool IsSet => Entry.IsSet;
		public bool CanReset => Entry.IsSet && Entry.Group != PropertyGroup.Element && !(Entry.Group == PropertyGroup.Packing && Entry.Name == "Position");
		public string Kind => Entry.IsReadOnly ? "ReadOnly" : Entry.Kind.ToString();
		public IReadOnlyList<string> Options => Entry.Options;

		public string Group
		{
			get {
				switch(Entry.Group) {
					case PropertyGroup.Element: return "Элемент";
					case PropertyGroup.Property: return "Свойства";
					case PropertyGroup.Packing: return "Размещение";
					default: return "События";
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
			Entry = entry;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}
	}

	/// <summary>Категория контролов в списке.</summary>
	public sealed class PaletteGroup : INotifyPropertyChanged
	{
		private bool isExpanded;

		public PaletteGroup(string name, bool isExpanded)
		{
			Name = name;
			this.isExpanded = isExpanded;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		public string Name { get; }

		public bool IsExpanded
		{
			get => isExpanded;
			set {
				isExpanded = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
			}
		}
	}

	public sealed class PaletteItem
	{
		public PaletteGroup Group { get; set; }
		/// <summary>Файл картинки из библиотеки контролов.</summary>
		public byte[] Icon { get; set; }
		/// <summary>Контур вместо картинки, если библиотека её не даёт.</summary>
		public string Shape { get; set; }
		public bool ShowNamespace { get; set; }
		public string Type { get; set; }
		public string Name => Type.Substring(Type.LastIndexOf('.') + 1);
		public string Namespace => Type.Contains(".") ? Type.Substring(0, Type.LastIndexOf('.')) : "";
	}

	/// <summary>Состояние окна без самого окна: что открыто, выбрано, нарисовано и изменено.</summary>
	public sealed class DesignerModel : INotifyPropertyChanged, IDisposable
	{
		private sealed class Tools
		{
			public TypeCatalog Catalog;
			public Conventions Conventions;
		}

		private static readonly string[] basic = {
			"Gtk.VBox", "Gtk.HBox", "Gtk.Table", "Gtk.Label", "Gtk.Button", "Gtk.Entry", "Gtk.CheckButton", "Gtk.RadioButton", "Gtk.ToggleButton", "Gtk.SpinButton", "Gtk.ComboBox",
			"Gtk.TreeView", "Gtk.TextView", "Gtk.ScrolledWindow", "Gtk.Notebook", "Gtk.Frame", "Gtk.Expander", "Gtk.HPaned", "Gtk.VPaned", "Gtk.HSeparator", "Gtk.VSeparator", "Gtk.Image", "Gtk.ProgressBar", "Gtk.EventBox", "Gtk.Alignment"
		};

		private const string Containers = "Контейнеры", Widgets = "Виджеты", Others = "Прочие", OwnViews = "Виды проекта";
		/// <summary>Контейнеры в палитре самого Stetic. У остальных классов GTK# там категория widget.</summary>
		private static readonly HashSet<string> containers = new HashSet<string> {
			"Gtk.Alignment", "Gtk.EventBox", "Gtk.Expander", "Gtk.Fixed", "Gtk.Frame", "Gtk.HBox", "Gtk.HButtonBox", "Gtk.HPaned", "Gtk.Notebook", "Gtk.ScrolledWindow",
			"Gtk.Table", "Gtk.VBox", "Gtk.VButtonBox", "Gtk.VPaned"
		};

		/// <summary>Собственные простые контуры 16×16 для контролов без значка в библиотеках.</summary>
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
			["Gtk.Statusbar"] = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,10.5 H14.5 M3.5,12 H8",
			["Gtk.Arrow"] = "M5,3 L11,8 L5,13 Z",
			["Gtk.Calendar"] = "M1.5,3 H14.5 V14 H1.5 Z M1.5,6 H14.5 M5.8,6 V14 M10.2,6 V14 M1.5,10 H14.5"
		};
		private const string ViewShape = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5.5 H14.5";
		private const string ControlShape = "M3.5,3.5 H12.5 V12.5 H3.5 Z";

		private readonly Dictionary<string, PaletteGroup> paletteGroups = new Dictionary<string, PaletteGroup>();
		private Dictionary<PaletteGroup, bool> expandedBeforeSearch;
		private readonly RenderClient renderer;
		private readonly Func<string, TypeCatalog> openCatalog;
		private readonly Dictionary<string, ViewEditor> editors = new Dictionary<string, ViewEditor>();
		private readonly Dictionary<string, IReadOnlyDictionary<string, string>> defaults = new Dictionary<string, IReadOnlyDictionary<string, string>>();
		private readonly HashSet<string> pendingCode = new HashSet<string>();
		private SteticDocument document;
		private Task<Tools> tools;
		private Tools ready;
		private string search = "", paletteSearch = "";
		private bool groupByNamespace;
		private bool showHidden, showAll, showEmpty = true;
		private int version;

		public DesignerModel(RenderClient renderer, Func<string, TypeCatalog> openCatalog)
		{
			this.renderer = renderer;
			this.openCatalog = openCatalog;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		public string SteticFile { get; private set; }
		public string CurrentView { get; private set; }
		public ElementNode Root { get; private set; }
		public ElementNode Selected { get; private set; }
		public RenderResult Picture { get; private set; }
		public string CodeStatus { get; private set; } = "";
		public IReadOnlyList<string> CodeDifferences { get; private set; } = new string[0];
		public string Error { get; private set; } = "";
		public bool IsBusy { get; private set; }
		public IReadOnlyList<DetailRow> Details { get; private set; } = new DetailRow[0];
		/// <summary>Виды, изменённые и здесь, и на диске.</summary>
		public IReadOnlyList<string> Conflicts { get; private set; } = new string[0];

		public IReadOnlyList<string> ModifiedViews => document == null ? new string[0] : document.Views.Where(v => v.IsModified).Select(v => v.Id).Concat(pendingCode).Distinct().ToArray();
		public bool IsModified => ModifiedViews.Count > 0;
		public bool CanUndo => CurrentEditor?.CanUndo == true;
		public bool CanRedo => CurrentEditor?.CanRedo == true;
		public bool CanEditSelected => Selected != null && Selected != Root && !Selected.IsEmpty;
		public bool CanDeleteSelected => Selected != null && Selected != Root;

		public IReadOnlyList<string> Views => document == null ? new string[0] : (IReadOnlyList<string>)document.Views.Select(v => v.Id).Where(v => Matches(v, search)).OrderBy(i => i, StringComparer.OrdinalIgnoreCase).ToList();
		public IReadOnlyList<string> Problems => Picture?.Problems ?? new List<string>();

		public string Search
		{
			get => search;
			set {
				search = value ?? "";
				Changed();
				Changed(nameof(Views));
			}
		}

		public string PaletteSearch
		{
			get => paletteSearch;
			set {
				paletteSearch = value ?? "";
				// Найденное должно быть видно сразу, а после поиска группы возвращаются в прежнее состояние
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

		/// <summary>Контролы, которые уже встречаются в проекте, частые сверху, затем стандартные и виды проекта.</summary>
		public IReadOnlyList<PaletteItem> Palette
		{
			get {
				if(ready == null || document == null)
					return new PaletteItem[0];
				var own = new HashSet<string>(document.Views.Where(v => v.Element.Class() == "Gtk.Bin").Select(v => v.Id));
				var used = ready.Conventions.Classes.Where(c => !own.Contains(c.Key) && c.Key != "Gtk.Bin" && c.Key != "Gtk.Viewport" && ready.Catalog.Is(c.Key, "Gtk.Widget") && !ready.Catalog.Is(c.Key, "Gtk.Window"))
					.OrderByDescending(c => c.Value).Select(c => c.Key);
				var crowded = new HashSet<string>(own.Select(v => new PaletteItem { Type = v }.Namespace));
				return used.Concat(basic.Where(b => ready.Catalog.Find(b) != null)).Concat(own.OrderBy(i => i, StringComparer.OrdinalIgnoreCase)).Distinct()
					.Where(t => Matches(t, paletteSearch)).Select(t => NewItem(t, own.Contains(t), crowded))
					.OrderBy(i => Order(i.Group.Name)).ThenBy(i => i.Group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
			}
		}

		/// <summary>Группировать контролы по namespace, а не по категории.</summary>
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
				item.Shape = shapes.TryGetValue(type, out var shape) ? shape : isView ? ViewShape : ControlShape;
			// Видов сотни, поэтому их группы сначала свёрнуты
			item.Group = groupByNamespace ? Group(item.Namespace.Length > 0 ? item.Namespace : "Без namespace", !crowded.Contains(item.Namespace)) : Group(Category(type, isView), !isView);
			return item;
		}

		/// <summary>Категория из атрибута класса, как в палитре MonoDevelop. У контролов GTK# она задана самим Stetic.</summary>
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
			// Состояние групп помнится отдельно для каждого способа группировки
			string key = (groupByNamespace ? "namespace " : "category ") + name;
			if(!paletteGroups.TryGetValue(key, out var group)) {
				paletteGroups[key] = group = new PaletteGroup(name, isExpanded || expandedBeforeSearch != null);
				if(expandedBeforeSearch != null)
					expandedBeforeSearch[group] = isExpanded;
			}
			return group;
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
		private ViewEditor CurrentEditor => CurrentView != null && editors.TryGetValue(CurrentView, out var editor) ? editor : null;

		#region Открытие и просмотр

		/// <summary>Принимает gui.stetic, каталог проекта или файл вида из IDE.</summary>
		public async Task OpenAsync(string path)
		{
			try {
				string file = SteticProject.FindSteticFile(path);
				if(file != SteticFile) {
					document = await Task.Run(() => SteticDocument.Load(file));
					SteticFile = file;
					CurrentView = null;
					editors.Clear();
					pendingCode.Clear();
					Conflicts = new string[0];
					ResetLibraries();
				}
				Error = "";
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail(ex.Message);
				return;
			}
			Changed(nameof(SteticFile));
			Changed(nameof(Views));
			NotifyState();
			string view = SteticProject.FindViewForFile(document, path);
			if(view != null)
				await ShowAsync(view);
		}

		public Task ShowAsync(string view)
		{
			CurrentView = view;
			Root = ElementNode.From(document.FindView(view).Element, showEmpty);
			Selected = Root;
			Picture = null;
			Notify();
			return RefreshAsync();
		}

		public async Task SelectAsync(string id)
		{
			var node = Root?.All().FirstOrDefault(n => n.Id == id);
			if(node == null || node == Selected)
				return;
			Selected = node;
			Changed(nameof(Selected));
			Changed(nameof(CanEditSelected));
			UpdateDetails();
			Changed(nameof(SelectionBounds));
			var known = node.IsEmpty ? Task.CompletedTask : LoadDefaultsAsync(node.Type);
			// Вкладку переключаем и тогда, когда выбран её заголовок: сам он виден всегда
			if(SelectionBounds == null || (node.Markup?.ParentNode as XmlElement)?["packing"]?.Value("type") == "tab")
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
			// Вместо исчезнувшего места выбираем его контейнер
			RebuildTree(!value && Selected.IsEmpty ? EmptySlot.ContainerOf(Selected.Id) : Selected.Id);
			Notify();
			return DrawAsync(++version);
		}

		/// <summary>Файл на диске изменился: перечитываем, сохраняя открытый вид, выбор и свои правки.</summary>
		public Task ReloadAsync() => ReloadAsync(false);

		private async Task ReloadAsync(bool force)
		{
			if(SteticFile == null)
				return;
			SteticDocument fresh;
			try {
				var current = document;
				string file = SteticFile;
				fresh = await Task.Run(() => {
					var bytes = File.ReadAllBytes(file);
					return bytes.SequenceEqual(current.SavedBytes()) ? current : SteticDocument.Parse(bytes);
				});
				if(current != document)
					return;
			} catch(Exception ex) when(IsFileProblem(ex)) {
				// Показываем прежнее состояние: файл мог быть записан наполовину
				Fail("gui.stetic не прочитан: " + ex.Message);
				return;
			}
			if(fresh == document) {
				if(Error.StartsWith("gui.stetic не прочитан"))
					Fail("");
				if(force && CurrentView != null)
					await RefreshAsync();
				return;
			}
			var conflicts = document.TransferChangesTo(fresh);
			if(conflicts.Count > 0) {
				Conflicts = conflicts;
				Changed(nameof(Conflicts));
				return;
			}
			await UseAsync(fresh);
		}

		/// <summary>Вид изменён и здесь, и на диске: оставить свою версию или взять чужую.</summary>
		public async Task ResolveConflictsAsync(bool keepMine)
		{
			SteticDocument fresh;
			try {
				fresh = await Task.Run(() => SteticDocument.Load(SteticFile));
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("gui.stetic не прочитан: " + ex.Message);
				return;
			}
			foreach(var id in document.TransferChangesTo(fresh)) {
				if(keepMine && fresh.FindView(id) is SteticView view)
					view.Replace(document.FindView(id).Element.OuterXml);
				else
					editors.Remove(id);
			}
			await UseAsync(fresh);
		}

		private async Task UseAsync(SteticDocument fresh)
		{
			Conflicts = new string[0];
			// История видов, которые изменились снаружи, больше не подходит к их разметке
			foreach(var id in editors.Keys.ToList()) {
				var view = fresh.FindView(id);
				if(view == null || document.FindView(id)?.Element.OuterXml != view.Element.OuterXml)
					editors.Remove(id);
				else if(ready != null)
					editors[id] = new ViewEditor(editors[id], fresh, view, ready.Catalog, ready.Conventions);
			}
			document = fresh;
			Error = "";
			Changed(nameof(Views));
			if(CurrentView != null && document.FindView(CurrentView) == null) {
				version++;
				IsBusy = false;
				CurrentView = null;
				Root = Selected = null;
				Picture = null;
				CodeStatus = "";
				CodeDifferences = new string[0];
			}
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
			foreach(var node in Root.All())
				node.IsExpanded = !collapsed.Contains(node.Id);
			Selected = Root.All().FirstOrDefault(n => n.Id == selected) ?? Root;
		}

		/// <summary>После пересборки проекта берём новые библиотеки.</summary>
		public Task ReloadLibrariesAsync()
		{
			if(SteticFile == null)
				return Task.CompletedTask;
			renderer.Restart();
			ResetLibraries();
			return ReloadAsync(true);
		}

		private async Task RefreshAsync()
		{
			int current = ++version;
			await Task.WhenAll(DrawAsync(current), CheckCodeAsync(current), Selected == null || Selected.IsEmpty ? Task.CompletedTask : LoadDefaultsAsync(Selected.Type));
		}

		private async Task DrawAsync(int current)
		{
			IsBusy = true;
			Changed(nameof(IsBusy));
			var view = document.FindView(CurrentView);
			var result = await renderer.RenderAsync(new RenderRequest {
				SteticFile = SteticFile, View = CurrentView, Markup = view.IsModified ? view.Element.OuterXml : "", Reveal = Selected?.Id ?? "", ShowHidden = showHidden, ShowEmpty = showEmpty
			});
			if(current != version)
				return;
			IsBusy = false;
			Picture = result;
			Error = result.Error;
			Notify();
		}

		private async Task CheckCodeAsync(int current)
		{
			CodeStatus = "Код сверяется…";
			CodeDifferences = new string[0];
			Changed(nameof(CodeStatus));
			var view = document.FindView(CurrentView);
			string status;
			IReadOnlyList<string> differences = new string[0];
			try {
				var types = await tools;
				if(current != version && CurrentView != view.Id)
					return;
				// Разметка читается здесь же, а не в фоне: её могут править
				string code = ViewCodeGenerator.Generate(view.Element, types.Catalog).Code;
				bool modified = view.IsModified;
				var check = await Task.Run(() => SteticProject.Compare(view.Id, CodeFile(view.Id), code));
				differences = check.Differences;
				status = check.State == CodeState.Missing ? "Файла с кодом нет"
					: modified ? "Правки не сохранены"
					: check.State == CodeState.Same ? "Код соответствует разметке" : "Код отличается от разметки: " + check.Differences.Count;
			} catch(Exception ex) when(ex is GenerationException || IsFileProblem(ex)) {
				status = "Код не сверить: " + ex.Message;
			}
			if(current != version && CurrentView != view.Id)
				return;
			CodeStatus = status;
			CodeDifferences = differences;
			Changed(nameof(CodeStatus));
			Changed(nameof(CodeDifferences));
		}

		private string CodeFile(string view) => Path.Combine(Path.GetDirectoryName(SteticFile), view + ".cs");

		private void ResetLibraries()
		{
			ready = null;
			defaults.Clear();
			string file = SteticFile;
			var loading = tools = Task.Run(() => {
				var types = openCatalog(file);
				// Своя копия разметки: основную в это время могут править
				var copy = SteticDocument.Load(file);
				var result = new Tools { Catalog = types, Conventions = new Conventions(copy, types) };
				foreach(var view in copy.Views.Take(100)) {
					try {
						ViewCodeGenerator.Generate(view.Element, types);
					} catch(GenerationException) {
						// О сбое конкретного вида скажет его собственная сверка
					}
				}
				return result;
			});
			WhenReady(loading);
		}

		private async void WhenReady(Task<Tools> loading)
		{
			try {
				var loaded = await loading;
				if(loading != tools)
					return;
				ready = loaded;
				foreach(var id in editors.Keys.ToList())
					editors[id] = new ViewEditor(editors[id], document, document.FindView(id), loaded.Catalog, loaded.Conventions);
				Changed(nameof(Palette));
				UpdateDetails();
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("Библиотеки не прочитаны: " + ex.Message);
			}
		}

		private async Task LoadDefaultsAsync(string type)
		{
			if(defaults.ContainsKey(type))
				return;
			var result = await renderer.RenderAsync(new RenderRequest { SteticFile = SteticFile, View = "", Describe = type });
			if(result.Error.Length > 0)
				return;
			defaults[type] = result.Defaults;
			if(Selected?.Type == type)
				UpdateDetails();
		}

		#endregion

		#region Правка

		/// <summary>Применяет правку к открытому виду. Возвращает false, если правка невозможна: причина в Error.</summary>
		public async Task<bool> EditAsync(Func<ViewEditor, string> edit)
		{
			if(CurrentView == null)
				return false;
			string view = CurrentView, selected = Selected.Id;
			Tools current;
			try {
				current = await tools;
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail("Править нельзя, библиотеки не прочитаны: " + ex.Message);
				return false;
			}
			if(view != CurrentView)
				return false;
			ready = current;
			if(!editors.TryGetValue(view, out var editor))
				editors[view] = editor = new ViewEditor(document, document.FindView(view), current.Catalog, current.Conventions);
			string before = document.FindView(view).Element.OuterXml;
			try {
				selected = edit(editor) ?? selected;
			} catch(EditException ex) {
				Fail(ex.Message);
				// Поле ввода должно вернуться к прежнему значению
				UpdateDetails();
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
			return EditAsync(e => {
				e.Delete(id);
				return parent?.Id;
			});
		}

		/// <summary>Правка из строки редактора свойств.</summary>
		public Task<bool> CommitAsync(DetailRow row, string value)
		{
			string id = Selected.Id, name = row.Entry.Name;
			bool reset = value.Length == 0 || value == row.Entry.Default;
			return EditAsync(e => {
				switch(row.Entry.Group) {
					case PropertyGroup.Element when name == "DesignSize":
						e.SetProperty(id, name, value);
						break;
					case PropertyGroup.Element:
						e.Rename(id, value);
						return value;
					case PropertyGroup.Property when reset:
						e.ResetProperty(id, name);
						break;
					case PropertyGroup.Property:
						e.SetProperty(id, name, value);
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

		/// <summary>Куда попадёт элемент, отпущенный над точкой картинки.</summary>
		public Tuple<string, Place> DropTarget(double x, double y)
		{
			var id = Picture?.ElementAt(x, y);
			var node = Root?.All().FirstOrDefault(n => n.Id == id);
			if(node == null || ready == null)
				return null;
			if(node.IsEmpty)
				return Tuple.Create(id, Place.Inside);
			var editor = new ViewEditor(document, document.FindView(CurrentView), ready.Catalog, ready.Conventions);
			if(node == Root || editor.Accepts(node.Markup))
				return Tuple.Create(id, Place.Inside);
			var bounds = Picture.Elements.First(e => e.Id == id);
			bool first = IsInRow(id) ? x < bounds.X + bounds.Width / 2.0 : y < bounds.Y + bounds.Height / 2.0;
			return Tuple.Create(id, first ? Place.Before : Place.After);
		}

		/// <summary>Соседи элемента стоят слева и справа, а не сверху и снизу.</summary>
		public bool IsInRow(string id)
		{
			var parent = Root?.All().FirstOrDefault(n => n.Children.Any(c => c.Id == id));
			return parent != null && ready != null && (ready.Catalog.Is(parent.Type, "Gtk.HBox") || ready.Catalog.Is(parent.Type, "Gtk.HButtonBox"));
		}

		/// <summary>Выбранное лежит в коробке, рядом можно добавить пустое место.</summary>
		public bool IsSelectedInBox
		{
			get {
				var parent = Root?.All().FirstOrDefault(n => n.Children.Contains(Selected));
				return parent != null && ready != null && ready.Catalog.Is(parent.Type, "Gtk.Box");
			}
		}

		/// <summary>Ячейка выбранного элемента, если он лежит в таблице: таблица, строка, столбец.</summary>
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
				entries.Add(new PropertyEntry { Name = "Пустое место", Value = Selected.Caption, IsReadOnly = true, IsSet = true });
				entries.Add(new PropertyEntry { Name = "Контейнер", Value = EmptySlot.ContainerOf(Selected.Id), IsReadOnly = true, IsSet = true });
			} else if(Selected != null && ready != null) {
				defaults.TryGetValue(Selected.Type, out var known);
				entries.AddRange(PropertyList.Describe(Selected.Markup, Selected == Root, ready.Catalog, ready.Conventions, known).Where(e => showAll || e.IsUsual));
			} else if(Selected != null) {
				entries.Add(new PropertyEntry { Name = "Имя", Value = Selected.Id, IsReadOnly = true, IsSet = true });
				entries.Add(new PropertyEntry { Name = "Класс", Value = Selected.Type, IsReadOnly = true, IsSet = true });
			}
			// Строки обновляются на месте, чтобы не терять прокрутку и поле ввода
			if(entries.Count == Details.Count && entries.Zip(Details, (e, r) => r.IsSameAs(e)).All(same => same)) {
				for(int i = 0; i < entries.Count; i++)
					Details[i].Update(entries[i]);
				return;
			}
			Details = entries.Select(e => new DetailRow(e, CommitAsync)).ToList();
			Changed(nameof(Details));
		}

		#endregion

		#region Сохранение

		/// <summary>Записывает разметку и код изменённых видов. Код всегда пересоздаётся из разметки.</summary>
		public async Task<bool> SaveAsync()
		{
			if(!IsModified)
				return true;
			// Файл мог измениться, а уведомление ещё не дойти
			await ReloadAsync(false);
			if(Conflicts.Count > 0 || Error.StartsWith("gui.stetic не прочитан"))
				return false;
			try {
				var types = (await tools).Catalog;
				string folder = Path.GetDirectoryName(SteticFile);
				var changed = ModifiedViews.Where(id => document.FindView(id) != null).Select(id => document.FindView(id)).ToList();
				// Весь код создаётся до первой записи: ошибка в одном виде не оставит проект сохранённым наполовину
				var checks = changed.Select(view => SteticProject.Compare(view.Id, CodeFile(view.Id), ViewCodeGenerator.Generate(view.Element, types).Code)).ToList();
				checks.Add(SteticProject.Compare(SteticProject.SharedFile, Path.Combine(folder, SteticProject.SharedFile), SharedCodeGenerator.Generate(document)));
				document.Save(SteticFile);
				pendingCode.Clear();
				pendingCode.UnionWith(checks.Select(c => c.Id).Where(id => id != SteticProject.SharedFile));
				foreach(var check in checks) {
					SteticProject.Write(folder, check);
					pendingCode.Remove(check.Id);
				}
				Error = "";
			} catch(Exception ex) when(ex is GenerationException || IsFileProblem(ex)) {
				Fail("Не сохранено: " + ex.Message);
				NotifyState();
				return false;
			}
			NotifyState();
			if(CurrentView != null)
				await CheckCodeAsync(version);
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
			foreach(var name in new[] { nameof(Error), nameof(Conflicts), nameof(ModifiedViews), nameof(IsModified), nameof(CanUndo), nameof(CanRedo) })
				Changed(name);
		}

		private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

		public void Dispose() => renderer.Dispose();
	}
}

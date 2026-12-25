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
		public XmlElement Markup { get; set; }
		public List<ElementNode> Children { get; } = new List<ElementNode>();
		public string ShortType => Type.Substring(Type.LastIndexOf('.') + 1);

		public static ElementNode From(XmlElement widget)
		{
			var node = new ElementNode {
				Id = widget.GetAttribute("id"), Type = widget.GetAttribute("class"), Markup = widget,
				IsHidden = Named(widget, "Visible") == "False"
			};
			node.Children.AddRange(widget.ChildNodes.OfType<XmlElement>().Where(c => c.LocalName == "child" && c["widget"] != null).Select(c => From(c["widget"])));
			return node;
		}

		private static string Named(XmlElement element, string name) =>
			element.ChildNodes.OfType<XmlElement>().FirstOrDefault(p => p.LocalName == "property" && p.GetAttribute("name") == name)?.InnerText;

		public IEnumerable<ElementNode> All() => new[] { this }.Concat(Children.SelectMany(c => c.All()));
	}

	public sealed class DetailRow
	{
		public string Group { get; set; }
		public string Name { get; set; }
		public string Value { get; set; }
	}

	/// <summary>Состояние окна без самого окна: что открыто, выбрано и нарисовано.</summary>
	public sealed class DesignerModel : INotifyPropertyChanged, IDisposable
	{
		private readonly RenderClient renderer;
		private readonly Func<string, TypeCatalog> openCatalog;
		private SteticDocument document;
		private Task<TypeCatalog> catalog;
		private string search = "";
		private bool showHidden;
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

		public IReadOnlyList<string> Views => document == null ? new string[0] : (IReadOnlyList<string>)document.Views.Select(v => v.Id).Where(Matches).OrderBy(i => i, StringComparer.OrdinalIgnoreCase).ToList();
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

		public bool ShowHidden => showHidden;

		private bool Matches(string id) => search.Split(' ').All(part => id.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);

		/// <summary>Принимает gui.stetic, каталог проекта или файл вида из IDE.</summary>
		public async Task OpenAsync(string path)
		{
			try {
				string file = SteticProject.FindSteticFile(path);
				if(file != SteticFile) {
					document = await Task.Run(() => SteticDocument.Load(file));
					SteticFile = file;
					CurrentView = null;
					ResetCatalog();
				}
				Error = "";
			} catch(Exception ex) when(IsFileProblem(ex)) {
				Fail(ex.Message);
				return;
			}
			Changed(nameof(SteticFile));
			Changed(nameof(Views));
			Changed(nameof(Error));
			string view = SteticProject.FindViewForFile(document, path);
			if(view != null)
				await ShowAsync(view);
		}

		public Task ShowAsync(string view)
		{
			CurrentView = view;
			Root = ElementNode.From(document.FindView(view).Element);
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
			Changed(nameof(Details));
			Changed(nameof(SelectionBounds));
			// Вкладку переключаем и тогда, когда выбран её заголовок: сам он виден всегда
			if(SelectionBounds == null || IsTab(node))
				await DrawAsync(++version);
		}

		private static bool IsTab(ElementNode node) =>
			node.Markup.ParentNode is XmlElement child && child["packing"]?.ChildNodes.OfType<XmlElement>().Any(p => p.GetAttribute("name") == "type" && p.InnerText == "tab") == true;

		public Task SetShowHiddenAsync(bool value)
		{
			showHidden = value;
			return CurrentView == null ? Task.CompletedTask : DrawAsync(++version);
		}

		/// <summary>Файл на диске изменился: перечитываем, сохраняя открытый вид и выбор.</summary>
		public async Task ReloadAsync()
		{
			if(SteticFile == null)
				return;
			try {
				document = await Task.Run(() => SteticDocument.Load(SteticFile));
			} catch(Exception ex) when(IsFileProblem(ex)) {
				// Показываем прежнее состояние: файл мог быть записан наполовину
				Fail("gui.stetic не прочитан: " + ex.Message);
				return;
			}
			Error = "";
			string selected = Selected?.Id;
			var view = CurrentView == null ? null : document.FindView(CurrentView);
			Changed(nameof(Views));
			if(view == null) {
				version++;
				IsBusy = false;
				CurrentView = null;
				Root = Selected = null;
				Picture = null;
				CodeStatus = "";
				CodeDifferences = new string[0];
				Notify();
				return;
			}
			Root = ElementNode.From(view.Element);
			Selected = Root.All().FirstOrDefault(n => n.Id == selected) ?? Root;
			Notify();
			await RefreshAsync();
		}

		/// <summary>После пересборки проекта берём новые библиотеки.</summary>
		public Task ReloadLibrariesAsync()
		{
			renderer.Restart();
			ResetCatalog();
			return ReloadAsync();
		}

		private async Task RefreshAsync()
		{
			int current = ++version;
			await Task.WhenAll(DrawAsync(current), CheckCodeAsync(current));
		}

		private async Task DrawAsync(int current)
		{
			IsBusy = true;
			Changed(nameof(IsBusy));
			var result = await renderer.RenderAsync(new RenderRequest { SteticFile = SteticFile, View = CurrentView, Reveal = Selected?.Id ?? "", ShowHidden = showHidden });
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
				var types = await catalog;
				var check = await Task.Run(() => {
					lock(types)
						return SteticProject.Compare(view.Id, Path.Combine(Path.GetDirectoryName(SteticFile), view.Id + ".cs"), ViewCodeGenerator.Generate(view.Element, types).Code);
				});
				differences = check.Differences;
				status = check.State == CodeState.Same ? "Код соответствует разметке"
					: check.State == CodeState.Missing ? "Файла с кодом нет" : "Код отличается от разметки: " + check.Differences.Count;
			} catch(Exception ex) when(ex is GenerationException || IsFileProblem(ex)) {
				status = "Код не сверить: " + ex.Message;
			}
			if(current != version && view != document.FindView(CurrentView ?? ""))
				return;
			CodeStatus = status;
			CodeDifferences = differences;
			Changed(nameof(CodeStatus));
			Changed(nameof(CodeDifferences));
		}

		private void ResetCatalog()
		{
			var old = catalog;
			string file = SteticFile;
			catalog = Task.Run(() => openCatalog(file));
			old?.ContinueWith(t => {
				lock(t.Result)
					(t.Result as IDisposable)?.Dispose();
			}, TaskContinuationOptions.OnlyOnRanToCompletion);
		}

		public ElementBounds? SelectionBounds
		{
			get {
				if(Picture == null || Selected == null || Picture.Elements.All(e => e.Id != Selected.Id))
					return null;
				return Picture.Elements.First(e => e.Id == Selected.Id);
			}
		}

		public IReadOnlyList<DetailRow> Details
		{
			get {
				var rows = new List<DetailRow>();
				if(Selected == null)
					return rows;
				rows.Add(new DetailRow { Group = "Элемент", Name = "Имя", Value = Selected.Id });
				rows.Add(new DetailRow { Group = "Элемент", Name = "Класс", Value = Selected.Type });
				Add("Свойства", Selected.Markup, "property", p => p.InnerText);
				if((Selected.Markup.ParentNode as XmlElement)?["packing"] is XmlElement packing)
					Add("Размещение", packing, "property", p => p.InnerText);
				Add("События", Selected.Markup, "signal", s => s.GetAttribute("handler"));
				return rows;

				void Add(string group, XmlElement parent, string tag, Func<XmlElement, string> value) =>
					rows.AddRange(parent.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == tag && e.GetAttribute("name") != "MemberName")
						.Select(e => new DetailRow { Group = group, Name = e.GetAttribute("name"), Value = value(e) }));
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
			foreach(var name in new[] { nameof(CurrentView), nameof(Root), nameof(Selected), nameof(Picture), nameof(SelectionBounds), nameof(Details), nameof(Problems), nameof(Error), nameof(IsBusy), nameof(CodeStatus), nameof(CodeDifferences) })
				Changed(name);
		}

		private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

		public void Dispose() => renderer.Dispose();
	}
}

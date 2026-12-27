using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Editing and saving through the window state, on a copy of a small project.</summary>
	public class EditingAndSavingTests
	{
		private const string View = "Sample.Views.FilterView";
		private const string Other = "Sample.Views.FilterListView";
		private readonly Fixture fixture = Fixture.Get("Sample.Views");
		private TempProject project;
		private DesignerModel model;

		[SetUp]
		public async Task SetUp()
		{
			project = new TempProject();
			foreach(var file in fixture.Files.Where(f => f.Key != "types.txt"))
				File.WriteAllBytes(project.File(file.Key), file.Value);
			// The catalog of the large project also knows the standard controls
			model = new DesignerModel(new RenderClient(Paths.Renderer), f => new JoinedCatalog(fixture.NewCatalog(), Fixture.Get("Sample").NewCatalog()));
			await model.OpenAsync(project.File(View + ".cs"));
		}

		private sealed class JoinedCatalog : TypeCatalog
		{
			private readonly TypeCatalog[] parts;
			public JoinedCatalog(params TypeCatalog[] parts) => this.parts = parts;
			protected override CatalogType Load(string name) => parts.Select(p => p.Find(name)).FirstOrDefault(t => t != null);
		}

		[TearDown]
		public void TearDown()
		{
			model.Dispose();
			project.Dispose();
		}

		private string Box => model.Root.All().First(n => n.Type.EndsWith("VBox")).Id;
		private Task<bool> Add(string type = "Gtk.Entry") => model.EditAsync(e => e.Add(type, Box, Place.Inside));
		private Task<bool> Save() => model.SaveAsync();
		private string Read(string name) => File.ReadAllText(project.File(name));
		private string[] ChangedFiles() => Directory.GetFiles(project.GtkGui).Select(Path.GetFileName)
			.Where(f => !fixture.Files.TryGetValue(f, out var old) || !old.SequenceEqual(File.ReadAllBytes(project.File(f)))).OrderBy(f => f, StringComparer.Ordinal).ToArray();
		private void ChangeOnDisk(string from, string to)
		{
			string text = Read("gui.stetic"), changed = text.Replace(from, to);
			Assert.That(changed, Is.Not.EqualTo(text));
			File.WriteAllText(project.File("gui.stetic"), changed);
		}

		private string[] BarItems => model.Root.All().First(n => n.Id == "toolbar1").Children.Select(c => c.Caption).ToArray();
		private bool IsDrawn(string id) => model.Picture.Elements.Any(e => e.Id == id && e.Width > 10 && e.Height > 10);
		private DetailRow Row(string name) => model.Details.Single(d => d.Name == name);

		private async Task AddToolbar(params string[] buttons)
		{
			Assert.That(await Add("Gtk.Toolbar"), model.Error);
			foreach(var text in buttons) {
				await model.SelectAsync("toolbar1");
				Assert.That(await model.AddToBarAsync(text == "|"), model.Error);
				if(text != "|")
					Assert.That(await model.CommitAsync(Row("Label"), text), model.Error);
			}
		}

		[Test]
		public async Task ButtonsAreAddedToAToolbar()
		{
			Assert.That(model.CanAddToBar, Is.False);
			await AddToolbar();
			Assert.That(BarItems, Is.EqualTo(new[] { "New button" }), "the place for the first button");
			Assert.That(IsDrawn("toolbar1/0") && IsDrawn("toolbar1"));
			await model.SelectAsync("toolbar1/0");
			Assert.That(await model.AddToBarAsync(false), model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1#0"));
			Assert.That(model.Selected.ShortType, Is.EqualTo("Action"));
			Assert.That(BarItems, Is.EqualTo(new[] { "NewButtonAction" }));
			Assert.That(IsDrawn("toolbar1#0") && !model.Picture.Elements.Any(e => e.Id == "toolbar1/0"));

			Assert.That(await model.CommitAsync(Row("Label"), "Add"), model.Error);
			Assert.That(await model.CommitAsync(Row("StockId"), "gtk-add"), model.Error);
			Assert.That(await model.CommitAsync(Row("Tooltip"), "Hint"), model.Error);
			Assert.That(await model.CommitAsync(Row("Activated"), Row("Activated").Options[0]), model.Error);
			Assert.That(await model.AddToBarAsync(true), model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1#1"));
			Assert.That(model.Details.Select(d => d.Name), Is.EqualTo(new[] { "Class" }));
			Assert.That(await model.AddToBarAsync(false), model.Error);
			Assert.That(await model.CommitAsync(Row("Name"), "actionLast"), model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1#2"));
			Assert.That(BarItems, Is.EqualTo(new[] { "addAction", "separator", "actionLast" }));
			Assert.That(model.Picture.Elements.Select(e => e.Id), Does.Contain("toolbar1#0").And.Contain("toolbar1#1").And.Contain("toolbar1#2"));
			var button = model.Picture.Elements.First(e => e.Id == "toolbar1#0");
			Assert.That(model.Picture.ElementAt(button.X + 5, button.Y + 5), Is.EqualTo("toolbar1#0"));
			Assert.That(model.FindSelected(model.MarkupText, false), Is.Not.Null);
			Assert.That(model.FindSelected(model.CodeText, true), Is.Not.Null);

			Assert.That(await Save(), model.Error);
			string code = Read(View + ".cs");
			Assert.That(code, Does.Contain("new global::Gtk.Action(\"addAction\", global::Mono.Unix.Catalog.GetString(\"Add\"), global::Mono.Unix.Catalog.GetString(\"Hint\"), \"gtk-add\")"));
			Assert.That(code, Does.Contain("this.addAction.Activated += new global::System.EventHandler(this.OnAddActionActivated)").And.Contain("action=\\'actionLast\\'"));

			// The code of the program may already use the saved name
			await model.SelectAsync("toolbar1#0");
			Assert.That(await model.CommitAsync(Row("StockId"), "gtk-open"), model.Error);
			Assert.That(BarItems[0], Is.EqualTo("addAction"));
			for(int i = 0; i < 12 && model.CanUndo; i++)
				await model.UndoAsync();
			Assert.That(model.Root.All().Any(n => n.Id == "toolbar1"), Is.False);
			Assert.That(model.Selected, Is.Not.Null);
		}

		[Test]
		public async Task ButtonsOfAToolbarAreMovedAndDeleted()
		{
			await AddToolbar("A", "|", "B", "C");
			await model.SelectAsync("toolbar1#3");
			Assert.That(model.CanEditSelected && model.CanDeleteSelected && !model.CanCopySelected);
			Assert.That(await model.EditAsync(e => e.MoveBy("toolbar1#3", -1)), model.Error);
			Assert.That(model.Selected.Caption + " " + model.Selected.Id, Is.EqualTo("CAction toolbar1#2"));
			Assert.That(await model.EditAsync(e => e.Move("toolbar1#0", "toolbar1#2", Place.After)), model.Error);
			Assert.That(BarItems, Is.EqualTo(new[] { "separator", "CAction", "AAction", "BAction" }));
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1#2"));
			Assert.That(await model.EditAsync(e => e.Move("toolbar1#3", "toolbar1#0", Place.Before)), model.Error);
			Assert.That(BarItems, Is.EqualTo(new[] { "BAction", "separator", "CAction", "AAction" }));
			Assert.That(await model.EditAsync(e => e.Move("toolbar1#0", Box)), Is.False);
			Assert.That(model.Error, Does.Contain("only to a toolbar"));

			await model.SelectAsync("toolbar1#3");
			Assert.That(await model.DeleteAsync(), model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1#2"));
			Assert.That(model.MarkupText, Does.Not.Contain("AAction"), "the action goes with its button");
			foreach(var _ in BarItems)
				Assert.That(await model.DeleteAsync(), model.Error);
			Assert.That(BarItems, Is.EqualTo(new[] { "New button" }));
			Assert.That(model.Selected.Id, Is.EqualTo("toolbar1"));
			Assert.That(model.MarkupText, Does.Contain("<node name=\"toolbar1\" type=\"Toolbar\" />").And.Not.Contain("<action id"));
		}

		[Test]
		public async Task ControlsAreNotTakenIntoAToolbar()
		{
			await AddToolbar("Open");
			var bar = model.Picture.Elements.First(e => e.Id == "toolbar1");
			Assert.That(model.DropTarget(bar.X + 10, bar.Y + bar.Height / 2.0), Is.EqualTo(Tuple.Create("toolbar1", Place.Inside)));
			Assert.That(model.DropTarget(bar.X + 10, bar.Y + 1), Is.EqualTo(Tuple.Create("toolbar1", Place.Before)));
			Assert.That(model.DropTarget(bar.X + 10, bar.Y + bar.Height - 1), Is.EqualTo(Tuple.Create("toolbar1", Place.After)));
			Assert.That(model.DropTarget(bar.X + 10, bar.Y + bar.Height / 2.0, true)?.Item1, Is.EqualTo("toolbar1#0"));
			Assert.That(model.DropTarget(bar.X + 10, bar.Y - 5, true), Is.Null);
			foreach(var target in new[] { "toolbar1", "toolbar1#0" })
				foreach(var place in new[] { Place.Auto, Place.Inside }) {
					Assert.That(await model.EditAsync(e => e.Add("Gtk.Entry", target, place)), Is.False);
					Assert.That(model.Error, Does.Contain("Add button"));
				}
			Assert.That(await model.EditAsync(e => e.Add("Gtk.Entry", "toolbar1", Place.Before)), model.Error);
			string entry = model.Selected.Id;
			Assert.That(await model.EditAsync(e => e.Move(entry, "toolbar1")), Is.False);
			Assert.That(await model.EditAsync(e => e.Paste(e.Copy(entry), "toolbar1#0")), model.Error);
			Assert.That(model.Root.All().First(n => n.Id == Box).Children.Last().Id, Is.EqualTo(model.Selected.Id));
		}

		[Test]
		public void SharedActionsAreOnlyShown()
		{
			var document = SteticDocument.Parse("<stetic-interface><action-group name=\"Common\"><action id=\"act1\"><property name=\"Label\">Open</property></action></action-group>"
				+ "<widget class=\"Gtk.Bin\" id=\"Sample.View\"><child><widget class=\"Gtk.Toolbar\" id=\"bar1\"><node name=\"bar1\" type=\"Toolbar\"><node type=\"Toolitem\" action=\"act1\" /><node type=\"Toolitem\" action=\"gone\" /></node></widget></child></widget></stetic-interface>");
			var catalog = Fixture.Get("Sample").NewCatalog();
			var items = BarItem.Of((XmlElement)document.Views[0].Element.SelectSingleNode("child/widget"));
			Assert.That(items.Select(i => i.SharedGroup), Is.EqualTo(new[] { "Common", null }));
			Assert.That(PropertyList.Describe(items[0]).All(e => e.IsReadOnly) && PropertyList.Describe(items[0]).Any(e => e.Name == "Label" && e.Value == "Open"));
			Assert.That(PropertyList.Describe(items[1]).Select(e => e.Value), Is.EqualTo(new[] { "gone", "The action does not exist" }));
			var editor = new ViewEditor(document, document.Views[0], catalog, new Conventions(document, catalog));
			Assert.That(() => editor.SetProperty("bar1#0", "Label", "Other"), Throws.TypeOf<EditException>().With.Message.Contains("Common"));
			editor.Delete("bar1#0");
			Assert.That(document.Xml.OuterXml, Does.Contain("<action id=\"act1\">"));
		}

		[Test]
		public async Task EditIsDrawnSelectedAndNotWritten()
		{
			Assert.That(await Add(), Is.True, model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("entry1"));
			Assert.That(model.Picture.Elements.Select(e => e.Id), Does.Contain("entry1"));
			Assert.That(model.IsModified && model.CanUndo);
			Assert.That(model.CodeStatus, Is.EqualTo("Unsaved changes"));
			Assert.That(ChangedFiles(), Is.Empty);
			await model.UndoAsync();
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.CodeStatus, Is.EqualTo("The code matches the markup"));
			await model.RedoAsync();
			Assert.That(model.IsModified);
		}

		[Test]
		public async Task ViewIsResized()
		{
			string Size() => model.Root.Markup.GetAttribute("design-size");
			DetailRow Row(string name) => model.Details.Single(r => r.Name == name);
			string old = Size();
			await model.SelectAsync(View);
			Assert.That(Row("Design width").Value + " " + Row("Design height").Value, Is.EqualTo(old));
			Assert.That(model.Details.Select(r => r.Name), Does.Contain("WidthRequest").And.Contain("HeightRequest"));

			int width = model.Picture.Width;
			var size = model.ResizedBy(100, 0);
			Assert.That(size.Width, Is.EqualTo(width + 100));
			Assert.That(await model.ResizeAsync(size), model.Error);
			Assert.That(model.Picture.Width, Is.EqualTo(width + 100));
			Assert.That(Size(), Is.EqualTo(width + 100 + " " + old.Split(' ')[1]), "the height is left alone");
			Assert.That(Row("Design width").Value, Is.EqualTo((width + 100).ToString()));

			var smallest = model.ResizedBy(-9000, -9000);
			Assert.That(new[] { (int)smallest.Width, (int)smallest.Height }, Is.EqualTo(new[] { model.Picture.MinWidth, model.Picture.MinHeight }));
			await model.ResizeAsync(smallest);
			Assert.That(new[] { model.Picture.Width, model.Picture.Height }, Is.EqualTo(new[] { (int)smallest.Width, (int)smallest.Height }));
			await model.UndoAsync();
			await model.UndoAsync();
			Assert.That(Size(), Is.EqualTo(old));
			Assert.That(model.IsModified, Is.False);

			Assert.That(await model.CommitAsync(Row("Design height"), "tall"), Is.False);
			Assert.That(await model.CommitAsync(Row("Design height"), "765"), model.Error);
			Assert.That(model.Picture.Height, Is.EqualTo(765));
			await Save();
			Assert.That(ChangedFiles(), Is.EqualTo(new[] { "gui.stetic" }), "the size of a widget is not written to its code");
		}

		[Test]
		public async Task TextsFollowEditsAndMatchSavedFiles()
		{
			string saved = model.MarkupText, code = model.CodeText;
			Assert.That(Read("gui.stetic"), Does.Contain(saved));
			Assert.That(CodeComparer.Differences(Read(View + ".cs"), code), Is.Empty);
			await Add();
			Assert.That(model.MarkupText, Does.Contain("id=\"entry1\""));
			Assert.That(model.CodeText, Does.Contain("this.entry1 = new global::Gtk.Entry();"));
			string[] Changes(string before, string after, bool isCode) => LineDiff.Compare(before, after, isCode ? DesignerModel.CodeLineKey : (Func<string, string>)null)
				.Where(l => l.Change != LineChange.Same).Select(l => (l.Change == LineChange.Added ? "+" : "-") + l.Text.Trim()).ToArray();
			Assert.That(model.SavedMarkupText, Is.EqualTo(saved));
			Assert.That(model.SavedCodeText, Is.EqualTo(Read(View + ".cs")));
			var markupChanges = Changes(model.SavedMarkupText, model.MarkupText, false);
			Assert.That(markupChanges.First() + markupChanges.Last(), Is.EqualTo("+<child>+</child>"));
			Assert.That(markupChanges, Is.All.StartsWith("+"));
			Assert.That(Changes(model.SavedCodeText, model.CodeText, true), Does.Contain("+this.entry1 = new global::Gtk.Entry();").And.All.StartsWith("+"), "renumbered variables are not changes");
			string Part(string text, bool isCode) => model.FindSelected(text, isCode) is Tuple<int, int> part ? text.Substring(part.Item1, part.Item2) : null;
			Assert.That(Part(model.MarkupText, false), Is.EqualTo("<widget class=\"Gtk.Entry\" id=\"entry1\">"));
			Assert.That(Part(model.CodeText, true), Is.EqualTo("this.entry1 = new global::Gtk.Entry();"));
			await model.SelectAsync(View);
			Assert.That(Part(model.MarkupText, false), Does.Contain("id=\"" + View + "\""));
			Assert.That(Part(model.CodeText, true), Is.EqualTo("partial class FilterView"));
			await Save();
			Assert.That(Read("gui.stetic"), Does.Contain(model.MarkupText));
			Assert.That(Read(View + ".cs"), Is.EqualTo(model.CodeText));
			Assert.That(model.SavedCodeText, Is.EqualTo(model.CodeText));
			Assert.That(model.SavedMarkupText, Is.EqualTo(model.MarkupText));
			await model.UndoAsync();
			Assert.That(model.MarkupText, Is.EqualTo(saved));
			Assert.That(model.CodeText, Is.EqualTo(code));
			await model.ShowAsync(Other);
			Assert.That(model.MarkupText, Does.Contain("id=\"" + Other + "\""));
			Assert.That(model.CodeText, Does.Contain("partial class FilterListView"));
		}

		[Test]
		public async Task SaveWritesMarkupAndCodeOfChangedViewOnly()
		{
			await Add();
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(ChangedFiles(), Is.EqualTo(new[] { View + ".cs", "gui.stetic" }));
			Assert.That(Read(View + ".cs"), Does.Contain("this.entry1 = new global::Gtk.Entry();"));
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.CodeStatus, Is.EqualTo("The code matches the markup"));

			await model.UndoAsync();
			Assert.That(model.IsModified, "undoing after a save gives an unsaved change again");
			await Save();
			Assert.That(ChangedFiles(), Is.Empty, "undo and save bring the original files back");
		}

		[Test]
		public async Task ManualCodeIsReplaced()
		{
			string file = project.File(View + ".cs");
			File.WriteAllText(file, Read(View + ".cs").Replace("protected virtual void Build()\n\t\t{\n", "protected virtual void Build()\n\t\t{\n\t\t\tManual();\n"));
			Assert.That(Read(View + ".cs"), Does.Contain("Manual"));
			await Add();
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(Read(View + ".cs"), Does.Not.Contain("Manual").And.Contain("entry1"));
			Assert.That(model.CodeStatus, Is.EqualTo("The code matches the markup"));
		}

		[Test]
		public async Task ForeignChangeOfAnotherViewIsMerged()
		{
			await Add();
			ChangeOnDisk("id=\"" + Other + "\" design-size=\"", "id=\"" + Other + "\" design-size=\"1");
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(Read("gui.stetic"), Does.Contain("entry1").And.Contain("id=\"" + Other + "\" design-size=\"1"));
			Assert.That(model.CanUndo, "the edit history is not lost");
		}

		[TestCase(true)]
		[TestCase(false)]
		public async Task ForeignChangeOfTheSameViewIsConflict(bool keepMine)
		{
			await Add();
			ChangeOnDisk("id=\"" + View + "\" design-size=\"", "id=\"" + View + "\" design-size=\"1");
			Assert.That(await Save(), Is.False);
			Assert.That(model.Conflicts, Is.EqualTo(new[] { View }));
			Assert.That(Read("gui.stetic"), Does.Not.Contain("entry1"));
			await model.ResolveConflictsAsync(keepMine);
			Assert.That(model.Conflicts, Is.Empty);
			Assert.That(model.IsModified, Is.EqualTo(keepMine));
			Assert.That(model.Root.All().Any(n => n.Id == "entry1"), Is.EqualTo(keepMine));
			Assert.That(await Save(), Is.True);
			Assert.That(Read("gui.stetic").Contains("entry1"), Is.EqualTo(keepMine));
		}

		[Test]
		public async Task FailedCodeWriteCanBeRepeated()
		{
			await Add();
			using(File.Open(project.File(View + ".cs"), FileMode.Open, FileAccess.Read, FileShare.Read)) {
				Assert.That(await Save(), Is.False);
				Assert.That(model.Error, Does.StartWith("Not saved"));
				Assert.That(model.IsModified);
			}
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(Read(View + ".cs"), Does.Contain("entry1"));
			Assert.That(Directory.GetFiles(project.GtkGui).Length, Is.EqualTo(fixture.Files.Count - 1));
		}

		[Test]
		public async Task RowsEditPropertiesAndReturnToDefault()
		{
			await Add();
			DetailRow Row(string name) => model.Details.Single(r => r.Name == name && r.Entry.Group != PropertyGroup.Event);
			var sensitive = Row("Sensitive");
			Assert.That(sensitive.Flag && !sensitive.IsSet, "the own value is taken from the live control");
			await model.CommitAsync(sensitive, "False");
			Assert.That(model.Selected.Markup.Value("Sensitive"), Is.EqualTo("False"));
			Assert.That(Row("Sensitive"), Is.SameAs(sensitive), "the row is updated in place");
			await model.CommitAsync(sensitive, "True");
			Assert.That(model.Selected.Markup.Property("Sensitive"), Is.Null);

			model.ShowAllProperties = true;
			Assert.That(await model.CommitAsync(Row("MaxLength"), "many"), Is.False);
			Assert.That(model.Error, Does.Contain("MaxLength"));
			Assert.That(await model.CommitAsync(Row("MaxLength"), "20"), Is.True);
			Assert.That(model.Error, Is.Empty);

			await model.CommitAsync(Row("Name"), "entryName");
			Assert.That(model.Selected.Id, Is.EqualTo("entryName"));
			var changed = model.Details.Single(r => r.Name == "Changed");
			Assert.That(changed.Options, Is.EqualTo(new[] { "OnEntryNameChanged" }));
			await model.CommitAsync(changed, "OnEntryNameChanged");
			await Save();
			Assert.That(Read(View + ".cs"), Does.Contain("this.entryName.Changed += new global::System.EventHandler(this.OnEntryNameChanged);"));
		}

		[Test]
		public async Task DropTargetDependsOnPoint()
		{
			await model.EditAsync(e => e.Add("Gtk.HBox", Box, Place.Inside));
			string row = model.Selected.Id;
			await model.EditAsync(e => e.Add("Gtk.Entry", row, Place.Inside));
			string entry = model.Selected.Id;
			var bounds = model.Picture.Elements.Single(e => e.Id == entry);
			Assert.That(model.DropTarget(bounds.X + 2, bounds.Y + 2), Is.EqualTo(Tuple.Create(entry, Place.Before)));
			Assert.That(model.DropTarget(bounds.X + bounds.Width - 2, bounds.Y + 2), Is.EqualTo(Tuple.Create(entry, Place.After)));
			Assert.That(model.DropTarget(-5, -5), Is.Null);
		}

		[Test]
		public async Task EmptyPlacesAreDrawnSelectedAndFilled()
		{
			await Add("Gtk.HBox");
			string row = model.Selected.Id, slot = row + "/1";
			var bounds = model.Picture.Elements.Single(e => e.Id == slot);
			Assert.That(bounds.Width, Is.GreaterThanOrEqualTo(20));
			Assert.That(model.Picture.ElementAt(bounds.X + 3, bounds.Y + 3), Is.EqualTo(slot));
			Assert.That(model.DropTarget(bounds.X + 3, bounds.Y + 3), Is.EqualTo(Tuple.Create(slot, Place.Inside)));
			await model.SelectAsync(slot);
			Assert.That(model.Selected.IsEmpty && model.CanDeleteSelected && !model.CanEditSelected && model.IsSelectedInBox);
			Assert.That(model.Details.Select(r => r.Value), Is.EqualTo(new[] { "empty", row }));

			await model.EditAsync(e => e.Add("Gtk.Entry", slot));
			Assert.That(model.Root.All().Single(n => n.Id == row).Children.Select(n => n.Id), Is.EqualTo(new[] { row + "/0", "entry1", row + "/2" }));
			await model.SelectAsync(row + "/2");
			await model.DeleteAsync();
			Assert.That(model.Selected.Id, Is.EqualTo(row));
			await model.SelectAsync(row + "/0");
			await model.SetShowEmptyAsync(false);
			Assert.That(model.Selected.Id, Is.EqualTo(row));
			Assert.That(model.Root.All().Any(n => n.IsEmpty) || model.Picture.Elements.Any(e => EmptySlot.IsSlot(e.Id)), Is.False);
		}

		[TestCase("Gtk.Button", "Type", "Custom"), TestCase("Gtk.CheckButton", "HasLabel", "False")]
		public async Task ContentsOfButtonsAreDrawn(string type, string property, string value)
		{
			await Add(type);
			string id = model.Selected.Id;
			await model.EditAsync(e => {
				e.SetProperty(id, property, value);
				return id;
			});
			Assert.That(model.Picture.Elements.Single(e => e.Id == id + "/0").Width, Is.GreaterThanOrEqualTo(20));
			await model.EditAsync(e => e.Add("Gtk.Entry", id + "/0"));
			var entry = model.Picture.Elements.Single(e => e.Id == "entry1");
			Assert.That(entry.Width, Is.GreaterThan(20));
			Assert.That(model.Picture.ElementAt(entry.X + entry.Width / 2, entry.Y + entry.Height / 2), Is.EqualTo("entry1"));
			Assert.That(model.Error, Is.Empty);
		}

		[Test]
		public async Task TableCellsAreEmptyPlaces()
		{
			await Add("Gtk.Table");
			string table = model.Selected.Id;
			await model.SelectAsync(table + "/1,0");
			Assert.That(model.SelectedCell, Is.EqualTo(Tuple.Create(table, 1, 0)));
			Assert.That(model.Picture.Elements.Count(e => EmptySlot.IsSlot(e.Id) && e.Id.StartsWith(table)), Is.EqualTo(9));
		}

		[Test]
		public void PaletteOffersControlsAndViews()
		{
			Assert.That(model.Palette.Select(p => p.Type), Does.Contain("Gtk.Entry").And.Contain(Other).And.Not.Contain("Gtk.Bin"));
			model.PaletteSearch = "entry";
			Assert.That(model.Palette.All(p => p.Type.ToLower().Contains("entry")));
		}

		[Test]
		public void PaletteIsGroupedByCategory()
		{
			string GroupOf(string type) => model.Palette.Single(p => p.Type == type).Group.Name;
			Assert.That(new[] { GroupOf("Gtk.VBox"), GroupOf("Gtk.Entry"), GroupOf(Other) }, Is.EqualTo(new[] { "Containers", "Widgets", "Project views" }));
			var names = model.Palette.Select(p => p.Group.Name).ToList();
			Assert.That(names.Where((n, i) => i == 0 || names[i - 1] != n), Is.Unique, "each group is contiguous");
			Assert.That(names.First() + names.Last(), Is.EqualTo("ContainersProject views"));
		}

		[Test]
		public void SearchOpensGroupsAndRestoresThem()
		{
			var groups = model.Palette.Select(p => p.Group).Distinct().ToList();
			Assert.That(groups.Single(g => !g.IsExpanded).Name, Is.EqualTo("Project views"));
			model.ExpandPalette(false);
			groups[0].IsExpanded = true;
			model.PaletteSearch = "e";
			Assert.That(groups.All(g => g.IsExpanded));
			model.PaletteSearch = "en";
			model.PaletteSearch = "";
			Assert.That(groups.Where(g => g.IsExpanded), Is.EqualTo(groups.Take(1)));
			model.ExpandPalette(true);
			Assert.That(groups.All(g => g.IsExpanded));
		}

		[Test]
		public void PaletteIsGroupedByNamespace()
		{
			// Groups appear together with the list
			Assert.That(model.Palette, Is.Not.Empty);
			model.ExpandPalette(false);
			model.GroupByNamespace = true;
			Assert.That(model.Palette.All(p => p.Group.Name == p.Namespace && !p.ShowNamespace));
			Assert.That(model.Palette.First().Group.Name, Is.EqualTo("Gtk"));
			Assert.That(model.Palette.First().Group.IsExpanded, "collapsing categories does not affect the namespace groups");
			var views = model.Palette.Single(p => p.Type == Other).Group;
			Assert.That(views.IsExpanded, Is.False);
			model.PaletteSearch = "e";
			Assert.That(views.IsExpanded);
			model.GroupByNamespace = false;
			Assert.That(model.Palette.All(p => p.Group.IsExpanded), "search results stay visible when the grouping changes");
			model.PaletteSearch = "";
			Assert.That(model.Palette.Any(p => p.Group.IsExpanded), Is.False);
		}

		[Test]
		public void EveryPaletteItemHasIconOrShape()
		{
			Assert.That(model.Palette.All(p => p.Icon != null || p.Shape != null));
			foreach(var shape in model.Palette.Select(p => p.Shape).Where(s => s != null).Distinct())
				Assert.DoesNotThrow(() => Geometry.Parse(shape), shape);
			foreach(var node in model.Root.All()) {
				Assert.That(node.Icon != null ^ node.Shape != null, node.Id);
				if(model.Palette.FirstOrDefault(p => p.Type == node.Type) is PaletteItem item)
					Assert.That(new object[] { node.Icon, node.Shape }, Is.EqualTo(new object[] { item.Icon, item.Shape }), node.Id);
			}
		}

		[Test]
		public async Task DeleteSelectsParent()
		{
			await Add();
			await model.DeleteAsync();
			Assert.That(model.Selected.Id, Is.EqualTo(Box));
			var empty = model.Selected.Children.Last(c => EmptySlot.IsSlot(c.Id));
			await model.SelectAsync(empty.Id);
			await model.DeleteAsync();
			Assert.That(model.IsModified, Is.False, "adding and deleting leave no trace");
		}
	}
}

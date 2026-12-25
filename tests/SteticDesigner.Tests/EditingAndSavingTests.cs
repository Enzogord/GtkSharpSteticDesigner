using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using SteticDesigner.App;
using SteticDesigner.Core;

namespace SteticDesigner.Tests
{
	/// <summary>Правка и сохранение через состояние окна, на копии маленького проекта.</summary>
	public class EditingAndSavingTests
	{
		private const string View = "Sample.Views.FilterView";
		private const string Other = "Sample.Views.FilterListView";
		private readonly Fixture fixture = Fixture.Get("Sample.Views");
		private TempProject project;
		private DesignerModel model;
		private List<CodeLoss> asked;
		private SaveChoice answer;

		[SetUp]
		public async Task SetUp()
		{
			project = new TempProject();
			foreach(var file in fixture.Files.Where(f => f.Key != "types.txt"))
				File.WriteAllBytes(project.File(file.Key), file.Value);
			// Каталог большого проекта знает и стандартные контролы
			model = new DesignerModel(new RenderClient(Paths.Renderer), f => new JoinedCatalog(fixture.NewCatalog(), Fixture.Get("Sample").NewCatalog()));
			asked = new List<CodeLoss>();
			answer = SaveChoice.Overwrite;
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
		private Task<bool> Save() => model.SaveAsync(losses => {
			asked.AddRange(losses);
			return answer;
		});
		private string Read(string name) => File.ReadAllText(project.File(name));
		private string[] ChangedFiles() => Directory.GetFiles(project.GtkGui).Select(Path.GetFileName)
			.Where(f => !fixture.Files.TryGetValue(f, out var old) || !old.SequenceEqual(File.ReadAllBytes(project.File(f)))).OrderBy(f => f, StringComparer.Ordinal).ToArray();
		private void ChangeOnDisk(string from, string to)
		{
			string text = Read("gui.stetic"), changed = text.Replace(from, to);
			Assert.That(changed, Is.Not.EqualTo(text));
			File.WriteAllText(project.File("gui.stetic"), changed);
		}

		[Test]
		public async Task EditIsDrawnSelectedAndNotWritten()
		{
			Assert.That(await Add(), Is.True, model.Error);
			Assert.That(model.Selected.Id, Is.EqualTo("entry1"));
			Assert.That(model.Picture.Elements.Select(e => e.Id), Does.Contain("entry1"));
			Assert.That(model.IsModified && model.CanUndo);
			Assert.That(model.CodeStatus, Is.EqualTo("Правки не сохранены"));
			Assert.That(ChangedFiles(), Is.Empty);
			await model.UndoAsync();
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.CodeStatus, Is.EqualTo("Код соответствует разметке"));
			await model.RedoAsync();
			Assert.That(model.IsModified);
		}

		[Test]
		public async Task SaveWritesMarkupAndCodeOfChangedViewOnly()
		{
			await Add();
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(asked, Is.Empty);
			Assert.That(ChangedFiles(), Is.EqualTo(new[] { View + ".cs", "gui.stetic" }));
			Assert.That(Read(View + ".cs"), Does.Contain("this.entry1 = new global::Gtk.Entry();"));
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.CodeStatus, Is.EqualTo("Код соответствует разметке"));

			await model.UndoAsync();
			Assert.That(model.IsModified, "отмена после сохранения снова даёт несохранённую правку");
			await Save();
			Assert.That(ChangedFiles(), Is.Empty, "отмена и сохранение возвращают исходные файлы");
		}

		[Test]
		public async Task ManualCodeIsAskedAbout()
		{
			string file = project.File(View + ".cs");
			File.WriteAllText(file, Read(View + ".cs").Replace("protected virtual void Build()\n\t\t{\n", "protected virtual void Build()\n\t\t{\n\t\t\tManual();\n"));
			string manual = Read(View + ".cs");
			await Add();

			answer = SaveChoice.Cancel;
			Assert.That(await Save(), Is.False);
			Assert.That(asked.Single().Lines, Is.EqualTo(new[] { "-Manual()" }));
			Assert.That(Read("gui.stetic"), Is.EqualTo(fixture.Text("gui.stetic")));

			answer = SaveChoice.MarkupOnly;
			Assert.That(await Save(), Is.True);
			Assert.That(Read(View + ".cs"), Is.EqualTo(manual));
			Assert.That(Read("gui.stetic"), Does.Contain("entry1"));

			await Add();
			answer = SaveChoice.Overwrite;
			Assert.That(await Save(), Is.True);
			Assert.That(Read(View + ".cs"), Does.Not.Contain("Manual").And.Contain("entry2"));
		}

		[Test]
		public async Task ForeignChangeOfAnotherViewIsMerged()
		{
			await Add();
			ChangeOnDisk("id=\"" + Other + "\" design-size=\"", "id=\"" + Other + "\" design-size=\"1");
			Assert.That(await Save(), Is.True, model.Error);
			Assert.That(Read("gui.stetic"), Does.Contain("entry1").And.Contain("id=\"" + Other + "\" design-size=\"1"));
			Assert.That(model.CanUndo, "история правок не теряется");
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
				Assert.That(model.Error, Does.StartWith("Не сохранено"));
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
			Assert.That(sensitive.Flag && !sensitive.IsSet, "собственное значение берётся у живого контрола");
			await model.CommitAsync(sensitive, "False");
			Assert.That(model.Selected.Markup.Value("Sensitive"), Is.EqualTo("False"));
			Assert.That(Row("Sensitive"), Is.SameAs(sensitive), "строка обновляется на месте");
			await model.CommitAsync(sensitive, "True");
			Assert.That(model.Selected.Markup.Property("Sensitive"), Is.Null);

			model.ShowAllProperties = true;
			Assert.That(await model.CommitAsync(Row("MaxLength"), "много"), Is.False);
			Assert.That(model.Error, Does.Contain("MaxLength"));
			Assert.That(await model.CommitAsync(Row("MaxLength"), "20"), Is.True);
			Assert.That(model.Error, Is.Empty);

			await model.CommitAsync(Row("Имя"), "entryName");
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
		public void PaletteOffersControlsAndViews()
		{
			Assert.That(model.Palette.Select(p => p.Type), Does.Contain("Gtk.Entry").And.Contain(Other).And.Not.Contain("Gtk.Bin"));
			model.PaletteSearch = "entry";
			Assert.That(model.Palette.All(p => p.Type.ToLower().Contains("entry")));
		}

		[Test]
		public async Task DeleteSelectsParent()
		{
			await Add();
			await model.DeleteAsync();
			Assert.That(model.Selected.Id, Is.EqualTo(Box));
			Assert.That(model.IsModified, Is.False, "добавление и удаление не оставляют следа");
		}
	}
}

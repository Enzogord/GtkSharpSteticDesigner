using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Render
{
	/// <summary>
	/// A view as a real window that can be resized and clicked, filled with made up data. No code of the project runs: the window is built
	/// from the markup the same way as the picture.
	/// </summary>
	public sealed partial class ViewRenderer
	{
		/// <summary>
		/// Builds the window of the view. Returns null and reports to "result" if there is no such view. An offscreen window is for a picture only.
		/// </summary>
		public Gtk.Window Preview(RenderRequest request, bool offscreen, out RenderResult result)
		{
			Reset(request);
			showEmpty = false;
			var view = request.Markup.Length > 0 ? Parse(request.Markup) : Document.FindView(request.View)?.Element;
			if(view == null) {
				result = new RenderResult { Error = "gui.stetic has no view " + request.View };
				return null;
			}
			var window = offscreen ? new Gtk.Window(gtk_offscreen_window_new()) : new Gtk.Window(Gtk.WindowType.Toplevel);
			try {
				result = Fill(window, view, request, offscreen);
			} catch {
				window.Destroy();
				throw;
			}
			return window;
		}

		private RenderResult Fill(Gtk.Window window, XmlElement view, RenderRequest request, bool offscreen)
		{
			var root = CreateRoot(view, 0);
			window.Add(root);
			window.Title = (Value(view, "Title") ?? view.GetAttribute("id")) + " (preview: " + request.Preview + ")";
			var design = view.GetAttribute("design-size").Split(' ');
			var natural = root.SizeRequest();
			window.SetDefaultSize(Size(natural.Width, design, 0), Size(natural.Height, design, 1));
			window.ShowAll();
			bool everything = request.Preview == PreviewData.Everything;
			if(!everything)
				foreach(var widget in hidden)
					widget.Hide();
			Pump();
			// The data must not change the layout, so it is put in after the sizes are known
			new PreviewData(request.Preview).Fill(root);
			Pump();
			var result = new RenderResult { Problems = problems.Distinct().ToList() };
			if(offscreen) {
				using(var picture = TakePicture(window))
					if(picture == null)
						result.Error = "GTK did not return a picture";
					else {
						result.Png = picture.SaveToBuffer("png");
						result.Width = result.ImageWidth = picture.Width;
						result.Height = result.ImageHeight = picture.Height;
						result.Elements = elements.Select(e => Bounds(e.Key, e.Value, window)).Where(b => b.Width > 0).ToList();
					}
			}
			return result;
		}
	}

	/// <summary>Made up contents for the controls that the program fills at run time.</summary>
	internal sealed class PreviewData
	{
		public const string Usual = PreviewSets.Usual, Long = PreviewSets.LongTexts, Empty = PreviewSets.Empty, Everything = PreviewSets.Everything;
		private const int RowHeight = 18, ColumnWidth = 110;

		private readonly string set;
		private int number;

		public PreviewData(string set) => this.set = set;

		private string Text(string kind)
		{
			number++;
			return set == Long
				? kind + " " + number + ": a very long value that a person or a database may well put here, to see whether the window copes with it or grows out of the screen"
				: kind + " " + number;
		}

		public void Fill(Gtk.Widget widget)
		{
			if(set == Everything)
				widget.Sensitive = true;
			if(set != Empty)
				FillOne(widget);
			else if(widget is Gtk.TreeView table)
				FillTable(table);
			if(widget is Gtk.Container container)
				foreach(var child in container.Children.ToList())
					Fill(child);
		}

		private void FillOne(Gtk.Widget widget)
		{
			try {
				switch(widget) {
					case Gtk.TreeView table:
						FillTable(table);
						break;
					case Gtk.SpinButton spin:
						var range = spin.Adjustment;
						spin.Value = set == Long ? range.Upper - range.PageSize : Math.Max(range.Lower, Math.Min(range.Upper, 42));
						break;
					case Gtk.Entry entry when entry.Text.Length == 0 && !(entry.Parent is Gtk.ComboBoxEntry):
						entry.Text = Text("Text");
						break;
					case Gtk.TextView view when view.Buffer.Text.Length == 0:
						view.Buffer.Text = string.Join("\n", Enumerable.Range(1, 30).Select(i => Text("Line")));
						break;
					case Gtk.ComboBox combo:
						FillCombo(combo);
						break;
					// The labels the program writes into are empty or keep the name Stetic gave them
					case Gtk.Label label when label.Text.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(label.Text, @"^label\d+$"):
						label.Text = Text("Value");
						break;
					case Gtk.CheckButton check when !(check is Gtk.RadioButton):
						check.Active = number++ % 2 == 0;
						break;
					case Gtk.ProgressBar bar:
						bar.Fraction = 0.65;
						break;
					case Gtk.Scale scale:
						scale.Value = (scale.Adjustment.Lower + scale.Adjustment.Upper) / 2;
						break;
				}
			} catch(Exception) {
				// A control of a library may refuse the data, it stays as it is
			}
		}

		private void FillCombo(Gtk.ComboBox combo)
		{
			if(combo.Model == null) {
				var cell = new Gtk.CellRendererText();
				combo.PackStart(cell, true);
				combo.AddAttribute(cell, "text", 0);
				combo.Model = new Gtk.ListStore(typeof(string));
				if(combo is Gtk.ComboBoxEntry entry)
					entry.TextColumn = 0;
			}
			// The items listed in the markup stay
			if(combo.Model is Gtk.ListStore store && store.NColumns == 1 && !store.GetIterFirst(out _))
				for(int i = 0; i < 20; i++)
					store.AppendValues(Text("Item"));
			if(combo.Active < 0)
				combo.Active = 0;
		}

		/// <summary>
		/// More rows and columns than the table shows, so that its scroll bars appear. A table that cannot scroll in a direction gets only
		/// what fits, otherwise it would stretch the whole window.
		/// </summary>
		private void FillTable(Gtk.TreeView table)
		{
			if(table.Columns.Length > 0)
				return;
			var scroll = table.Parent as Gtk.ScrolledWindow;
			bool across = scroll != null && scroll.HscrollbarPolicy != Gtk.PolicyType.Never, down = scroll != null && scroll.VscrollbarPolicy != Gtk.PolicyType.Never;
			var area = table.Allocation;
			int columns = across ? Math.Max(6, area.Width / ColumnWidth + 3) : Math.Max(1, area.Width / ColumnWidth);
			int rows = set == Empty ? 0 : down ? Math.Max(50, area.Height / RowHeight + 30) : Math.Max(0, area.Height / (RowHeight + 6) - 1);
			var store = new Gtk.ListStore(Enumerable.Repeat(typeof(string), columns).ToArray());
			for(int row = 1; row <= rows; row++)
				store.AppendValues(Enumerable.Range(1, columns).Select(column => (object)(set == Long ? Text("Cell") : "Row " + row + ", " + column)).ToArray());
			for(int i = 0; i < columns; i++) {
				var column = new Gtk.TreeViewColumn("Column " + (i + 1), new Gtk.CellRendererText(), "text", i) { Resizable = true };
				if(across) {
					column.Sizing = Gtk.TreeViewColumnSizing.Fixed;
					column.FixedWidth = ColumnWidth;
				}
				table.AppendColumn(column);
			}
			table.HeadersVisible = table.HeadersVisible;
			table.Model = store;
		}
	}
}

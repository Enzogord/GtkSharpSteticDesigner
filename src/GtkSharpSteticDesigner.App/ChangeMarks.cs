using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>
	/// Colours the added and removed lines of a read-only text and puts + or - next to them, so colour is not the only sign.
	/// Also shows the line numbers and marks the line that was gone to.
	/// </summary>
	public sealed class ChangeMarks : AbstractMargin, IBackgroundRenderer
	{
		private static readonly Brush added = Frozen("#D7F5DD"), removed = Frozen("#FBDCDC"), addedSign = Frozen("#1B6E33"), removedSign = Frozen("#A32020"), current = Frozen("#240A6CFF"), currentEdge = Frozen("#0A6CFF"), number = Frozen("#66707A");
		private const double SignWidth = 20;
		private readonly TextEditor editor;
		private IReadOnlyList<DiffLine> lines = new DiffLine[0];
		private int firstLine = 1;
		private TextAnchor marked;

		/// <summary>Prepares the editor for showing text with changes.</summary>
		public ChangeMarks(TextEditor editor, string syntax)
		{
			this.editor = editor;
			SetSyntax(syntax);
			editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
			var area = editor.TextArea;
			area.LeftMargins.Insert(0, this);
			area.TextView.BackgroundRenderers.Add(this);
			// The text is read-only, so undo and redo belong to the window
			var commands = area.DefaultInputHandler.CommandBindings;
			foreach(var binding in commands.Where(b => b.Command == ApplicationCommands.Undo || b.Command == ApplicationCommands.Redo).ToList())
				commands.Remove(binding);
		}

		/// <summary>The syntax is a name of a built-in highlighting: XML or C#.</summary>
		public void SetSyntax(string syntax) => editor.SyntaxHighlighting = Highlighting(syntax);

		private static Brush Frozen(string color)
		{
			var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
			brush.Freeze();
			return brush;
		}

		/// <summary>The built-in colours are too bright to read on the red and green lines.</summary>
		private static IHighlightingDefinition Highlighting(string syntax)
		{
			var definition = HighlightingManager.Instance.GetDefinition(syntax);
			foreach(var color in definition.NamedHighlightingColors.Where(c => !c.IsFrozen)) {
				color.FontWeight = null;
				color.Foreground = new SimpleHighlightingBrush((Color)ColorConverter.ConvertFromString(ColorOf(color.Name)));
			}
			return definition;
		}

		private static string ColorOf(string name)
		{
			switch(name) {
				case "Comment": case "Preprocessor": return "#3A6B1F";
				case "XmlTag": return "#7D1A6B";
				case "AttributeName": return "#8A3B00";
				case "String": case "Char": return "#9A1515";
				case "NumberLiteral": return "#0B5F63";
				case "Entity": case "BrokenEntity": return "#0B5F63";
				case "MethodCall": return "#6A4A00";
				case "Punctuation": case "StringInterpolation": return "#000000";
				default: return "#0B2FC4";
			}
		}

		/// <summary>How many lines were coloured last time.</summary>
		public int Drawn { get; private set; }
		public bool IsLineMarked => marked != null && !marked.IsDeleted;
		public KnownLayer Layer => KnownLayer.Background;

		/// <summary>The number of the first line of the text in its file.</summary>
		public int FirstLine
		{
			get => firstLine;
			set {
				if(firstLine == value)
					return;
				firstLine = value;
				InvalidateMeasure();
				Redraw();
			}
		}

		/// <summary>Describes the lines of the text in the editor. Null means that nothing has changed.</summary>
		public void Show(IReadOnlyList<DiffLine> changes)
		{
			lines = changes ?? new DiffLine[0];
			InvalidateMeasure();
			Redraw();
		}

		/// <summary>The number shown next to a line of the editor, counted from 0. A removed line has its number in the old text.</summary>
		public int NumberOf(int line) => (line < lines.Count ? lines[line].Number : line + 1) + firstLine - 1;

		/// <summary>Marks the line with this position, a negative one removes the mark.</summary>
		public void MarkLine(int position)
		{
			marked = position < 0 || position > editor.Document.TextLength ? null : editor.Document.CreateAnchor(position);
			Redraw();
		}

		private void Redraw()
		{
			InvalidateVisual();
			editor.TextArea.TextView.InvalidateLayer(Layer);
		}

		protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
		{
			if(oldTextView != null)
				oldTextView.VisualLinesChanged -= OnLinesChanged;
			if(newTextView != null)
				newTextView.VisualLinesChanged += OnLinesChanged;
			base.OnTextViewChanged(oldTextView, newTextView);
		}

		private void OnLinesChanged(object sender, EventArgs e) => InvalidateVisual();

		private FormattedText Text(string text, Brush brush) => new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(editor.FontFamily.Source), editor.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

		protected override Size MeasureOverride(Size availableSize)
		{
			int last = (lines.Count > 0 ? lines.Max(l => l.Number) : editor.LineCount) + firstLine - 1;
			// The width does not jump while the text is short
			return new Size(Math.Ceiling(Text(new string('0', Math.Max(3, last.ToString().Length)), number).Width) + 7 + SignWidth, 0);
		}

		private LineChange ChangeOf(VisualLine line)
		{
			int number = line.FirstDocumentLine.LineNumber - 1;
			return number < lines.Count ? lines[number].Change : LineChange.Same;
		}

		private bool IsMarked(VisualLine line) => IsLineMarked && line.FirstDocumentLine.LineNumber == marked.Line;

		/// <summary>The part next to the text.</summary>
		protected override void OnRender(DrawingContext context)
		{
			Drawn = 0;
			if(TextView?.VisualLinesValid != true)
				return;
			foreach(var line in TextView.VisualLines) {
				var place = new Rect(0, line.VisualTop - TextView.VerticalOffset, ActualWidth, line.Height);
				var change = ChangeOf(line);
				if(change != LineChange.Same) {
					bool isAdded = change == LineChange.Added;
					context.DrawRectangle(isAdded ? added : removed, null, place);
					context.DrawText(Text(isAdded ? "+" : "-", isAdded ? addedSign : removedSign), new Point(ActualWidth - SignWidth + 6, place.Y));
					Drawn++;
				}
				var text = Text(NumberOf(line.FirstDocumentLine.LineNumber - 1).ToString(), change == LineChange.Added ? addedSign : change == LineChange.Removed ? removedSign : number);
				context.DrawText(text, new Point(ActualWidth - SignWidth - text.Width, place.Y));
				if(IsMarked(line)) {
					context.DrawRectangle(current, null, place);
					context.DrawRectangle(currentEdge, null, new Rect(0, place.Y, 3, place.Height));
				}
			}
		}

		/// <summary>The part behind the text.</summary>
		public void Draw(TextView textView, DrawingContext context)
		{
			if(!textView.VisualLinesValid)
				return;
			foreach(var line in textView.VisualLines) {
				var place = new Rect(0, line.VisualTop - textView.VerticalOffset, textView.ActualWidth, line.Height);
				var change = ChangeOf(line);
				if(change != LineChange.Same)
					context.DrawRectangle(change == LineChange.Added ? added : removed, null, place);
				if(IsMarked(line))
					context.DrawRectangle(current, null, place);
			}
		}
	}
}

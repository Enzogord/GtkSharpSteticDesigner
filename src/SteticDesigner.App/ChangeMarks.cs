using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SteticDesigner.Core;

namespace SteticDesigner.App
{
	/// <summary>Colours the added and removed lines behind a text box and puts + or - next to them, so colour is not the only sign.</summary>
	public sealed class ChangeMarks : FrameworkElement
	{
		private static readonly Brush added = Frozen("#D7F5DD"), removed = Frozen("#FBDCDC"), addedSign = Frozen("#1B6E33"), removedSign = Frozen("#A32020");
		private TextBox box;
		private bool isWaiting;
		private IReadOnlyList<LineChange> lines = new LineChange[0];

		private static Brush Frozen(string color)
		{
			var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
			brush.Freeze();
			return brush;
		}

		/// <summary>How many lines were coloured last time.</summary>
		public int Drawn { get; private set; }

		public void Show(TextBox target, IReadOnlyList<LineChange> changes)
		{
			box = target;
			lines = changes;
			InvalidateVisual();
		}

		protected override void OnRender(DrawingContext context)
		{
			Drawn = 0;
			if(box == null || lines.Count == 0 || !box.IsLoaded)
				return;
			int first = box.GetFirstVisibleLineIndex(), last = Math.Min(box.GetLastVisibleLineIndex(), lines.Count - 1);
			// While the window is being resized, this can run before the text box has laid out its lines for the new size
			if(!box.IsMeasureValid || !box.IsArrangeValid || last >= box.LineCount) {
				if(!isWaiting) {
					isWaiting = true;
					Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
						isWaiting = false;
						InvalidateVisual();
					}));
				}
				return;
			}
			for(int i = first; i >= 0 && i <= last; i++) {
				if(lines[i] == LineChange.Same)
					continue;
				var place = box.GetRectFromCharacterIndex(box.GetCharacterIndexFromLineIndex(i));
				if(place.IsEmpty)
					continue;
				bool isAdded = lines[i] == LineChange.Added;
				context.DrawRectangle(isAdded ? added : removed, null, new Rect(0, place.Y, ActualWidth, place.Height));
				var sign = new FormattedText(isAdded ? "+" : "-", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Consolas"), 13, isAdded ? addedSign : removedSign, VisualTreeHelper.GetDpi(this).PixelsPerDip);
				context.DrawText(sign, new Point(7, place.Y));
				Drawn++;
			}
		}
	}
}

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using SteticDesigner.App;

namespace SteticDesigner.Tests
{
	[Apartment(ApartmentState.STA)]
	public class CodeViewTests
	{
		/// <summary>The dispatcher is shut down at the end, so the thread is not shared with other tests.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void WindowWithChangesIsMaximized()
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
			try {
				foreach(int count in new[] { 30, 3000 })
					foreach(double position in new[] { 0, 0.5, 1 })
						Maximize(count, position);
			} finally {
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}

		private static void Maximize(int count, double position)
		{
			// Every line is changed, so each visible one is marked
			string Text(string end) => string.Join("\n", Enumerable.Range(0, count).Select(i => "line " + i + end));
			var view = new CodeView();
			var window = new Window { Content = view, Width = 500, Height = 300, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			try {
				view.Show(Text(" new"), Text(" old"));
				WindowPicture.Wait(Task.Delay(200));
				foreach(var size in new[] { new Size(1900, 1000), new Size(400, 200), new Size(2500, 1400) }) {
					view.Box.ScrollToVerticalOffset(position * view.Box.ExtentHeight);
					WindowPicture.Wait(Task.Delay(50));
					window.Width = size.Width;
					window.Height = size.Height;
					WindowPicture.Wait(Task.Delay(150));
					int visible = Math.Min(view.Box.LineCount, view.Box.GetLastVisibleLineIndex() - view.Box.GetFirstVisibleLineIndex() + 1);
					Assert.That(view.Marks.Drawn, Is.EqualTo(visible).And.GreaterThan(5), "all visible lines are marked after the resize");
				}
				Assert.That(view.GoToChange(true));
			} finally {
				window.Close();
			}
		}
	}
}

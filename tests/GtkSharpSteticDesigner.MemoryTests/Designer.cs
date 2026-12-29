using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>The real window of the designer outside the screen, with settings of its own.</summary>
	internal sealed class Designer : IDisposable
	{
		public readonly MainWindow Window;
		public readonly DesignerModel Model;

		public Designer(string settings)
		{
			SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
			Window = Outside(new MainWindow(Paths.Renderer, new UserSettings(settings)));
			Model = (DesignerModel)Window.DataContext;
			Model.Renamer = new CodeRenamer(Paths.Renamer);
			Window.Show();
			// What it loses would be hidden by a new process
			Renderer.MemoryLimit = long.MaxValue;
		}

		public RenderClient Renderer => (RenderClient)typeof(DesignerModel).GetField("renderer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Model);

		public static T Outside<T>(T window) where T : Window
		{
			window.WindowStartupLocation = WindowStartupLocation.Manual;
			window.Left = -20000;
			window.Top = 0;
			window.ShowActivated = window.ShowInTaskbar = false;
			return window;
		}

		/// <summary>Lets the window work until the task is done.</summary>
		public static void Wait(Task task)
		{
			var frame = new DispatcherFrame();
			task.ContinueWith(t => frame.Continue = false, TaskScheduler.Default);
			if(!task.IsCompleted)
				Dispatcher.PushFrame(frame);
			task.GetAwaiter().GetResult();
		}

		public static void Pause(int milliseconds) => Wait(Task.Delay(milliseconds));

		/// <summary>Everything that has been put off is done.</summary>
		public static void Idle()
		{
			for(int i = 0; i < 3; i++)
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
		}

		public void Open(string solution)
		{
			Wait(Window.OpenAsync(solution));
			if(Model.Error.Length > 0)
				throw new InvalidOperationException(Model.Error);
		}

		public void Show(string view)
		{
			Wait(Model.ShowAsync(view));
			if(Model.Error.Length > 0)
				throw new InvalidOperationException(Model.Error);
		}

		public void Edit(Action<ViewEditor> edit)
		{
			var editing = Model.EditAsync(e => {
				edit(e);
				return null;
			});
			Wait(editing);
			if(!editing.Result)
				throw new InvalidOperationException(Model.Error);
		}

		/// <summary>What must be gone together with an opened solution.</summary>
		public IEnumerable<WeakReference> PartsOfSolution() => Model.Projects.SelectMany(p => new object[] { p, p.Document, p.Ready, p.Ready?.Catalog }).Where(o => o != null).Select(o => new WeakReference(o)).ToList();

		public void Dispose()
		{
			Window.Close();
			Dispatcher.CurrentDispatcher.InvokeShutdown();
		}
	}
}

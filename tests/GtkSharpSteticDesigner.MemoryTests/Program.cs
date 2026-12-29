using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>A designer outside the screen that is going to be killed: settings file, solution, and "preview" or "rename" for what it does meanwhile.</summary>
	public static class Program
	{
		[STAThread]
		public static int Main(string[] arguments)
		{
			if(arguments.Length != 3)
				return 1;
			var designer = new Designer(arguments[0]);
			designer.Open(arguments[1]);
			designer.Show("App.Table");
			if(arguments[2] == "preview")
				Designer.Wait(designer.Model.PreviewAsync(PreviewSets.Usual, -20000));
			Console.WriteLine("ready");
			if(arguments[2] == "rename")
				RepeatSearch(designer);
			// Nobody may be left to kill it
			Task.Delay(120000).ContinueWith(t => Environment.Exit(2));
			Dispatcher.Run();
			return 0;
		}

		private static async void RepeatSearch(Designer designer)
		{
			while(true)
				await designer.Model.FindRenameAsync(designer.Model.NewRename(designer.Model.CurrentItem, "Other"));
		}
	}
}

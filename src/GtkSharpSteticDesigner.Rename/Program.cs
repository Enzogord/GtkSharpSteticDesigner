using System;
using System.IO;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Rename
{
	/// <summary>Reads one request from the standard input, finds what the compiler would rename and writes it to the standard output. Files are only read.</summary>
	public static class Program
	{
		public static int Main()
		{
			var output = Console.OpenStandardOutput();
			// The answer has the output for itself
			Console.SetOut(TextWriter.Null);
			try {
				var request = CodeRenameRequest.Read(new BinaryReader(Console.OpenStandardInput()));
				var result = new Renaming(request).RunAsync().GetAwaiter().GetResult();
				result.Write(new BinaryWriter(output));
				return 0;
			} catch(Exception ex) {
				ex = ex.GetBaseException();
				Console.Error.WriteLine((ex is EditException || ex is IOException || ex is UnauthorizedAccessException ? "" : ex.GetType().Name + ": ") + ex.Message + "\n" + ex);
				return 1;
			}
		}
	}
}

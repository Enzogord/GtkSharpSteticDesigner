using System;
using System.IO;
using System.Linq;
using System.Text;

namespace GtkSharpSteticDesigner.Mcp
{
	/// <summary>
	/// The MCP server of the designer. An agent starts it and talks to it through the standard streams, and it passes the calls to an open designer window.
	/// </summary>
	public static class Program
	{
		public static int Main(string[] args)
		{
			// --pipe replaces the search for open windows, for tests
			var pipes = args.Length > 0 && args[0] == "--pipe" ? args.Skip(1).ToArray() : null;
			var encoding = new UTF8Encoding(false);
			var input = new StreamReader(Console.OpenStandardInput(), encoding);
			var output = new StreamWriter(Console.OpenStandardOutput(), encoding) { NewLine = "\n", AutoFlush = true };
			// Nothing else may get into the output
			Console.SetOut(TextWriter.Null);
			using(var windows = new Windows(pipes)) {
				var server = new McpServer(windows.Call);
				string line;
				while((line = input.ReadLine()) != null) {
					if(line.Trim().Length == 0)
						continue;
					try {
						if(server.Handle(line) is string answer)
							output.WriteLine(answer);
					} catch(IOException) {
						// The agent has gone
						return 0;
					}
				}
			}
			return 0;
		}
	}
}

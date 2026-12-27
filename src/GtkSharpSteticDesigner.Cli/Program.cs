using System;
using System.IO;
using System.Linq;
using System.Text;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Cli
{
	public static class Program
	{
		public const int Success = 0;
		public const int HasDifferences = 1;
		public const int Failure = 2;

		private const string Usage = "stetic check <project> [view]             compare the code with the markup without writing anything\n"
			+ "stetic check <solution.sln>                 check all projects of a solution, dependencies first\n"
			+ "stetic generate <project> <view>          generate the code of a view, replacing the existing file\n"
			+ "stetic snapshot <project> <file>          save information about the controls\n"
			+ "Project: a folder, gui.stetic or any file inside the project. The shared file is addressed as the view generated.cs.\n"
			+ "Exit codes: 0 - success, 1 - differences found, 2 - error.";

		public static int Main(string[] args)
		{
			Console.OutputEncoding = Encoding.UTF8;
			return Run(args, Console.Out, Console.Error, SteticProject.Open);
		}

		public static int Run(string[] args, TextWriter output, TextWriter error, Func<string, SteticProject> open)
		{
			if(args.Length < 2) {
				error.WriteLine(Usage);
				return Failure;
			}
			try {
				if(SteticSolution.IsSolution(args[1]) && args[0] == "check" && args.Length == 2)
					return CheckSolution(SteticSolution.Load(args[1]), output, error);
				using(var project = open(args[1])) {
					foreach(var problem in project.Problems)
						error.WriteLine(problem);
					switch(args[0]) {
						case "check" when args.Length <= 3:
							return Check(project, args.Skip(2).FirstOrDefault(), output, error);
						case "generate" when args.Length == 3:
							return Generate(project, args[2], output, error);
						case "snapshot" when args.Length == 3:
							foreach(var view in project.Document.Views)
								ViewCodeGenerator.Generate(view.Element, project.Catalog);
							using(var writer = new StreamWriter(args[2], false, new UTF8Encoding(false)))
								project.Catalog.WriteSnapshot(writer);
							return Success;
					}
				}
			} catch(Exception ex) when(ex is IOException || ex is GenerationException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException || ex is InvalidDataException) {
				error.WriteLine(ex.Message);
				return Failure;
			}
			error.WriteLine(Usage);
			return Failure;
		}

		/// <summary>Checks all projects of a solution, dependencies first.</summary>
		private static int CheckSolution(SteticSolution solution, TextWriter output, TextWriter error)
		{
			int result = Success;
			foreach(var item in solution.Projects) {
				output.WriteLine("== " + item.Name);
				using(var project = SteticProject.Open(item.SteticFile, solution)) {
					foreach(var problem in project.Problems)
						error.WriteLine(problem);
					result = Math.Max(result, Check(project, null, output, error));
				}
			}
			return result;
		}

		private static ViewCheck Find(SteticProject project, string id)
		{
			if(id == SteticProject.SharedFile)
				return project.CheckShared();
			var group = project.Document.SharedGroups.FirstOrDefault(g => g.GetAttribute("name") == id);
			if(group != null)
				return project.CheckGroup(group);
			var view = project.Document.FindView(id) ?? throw new GenerationException("gui.stetic has no view " + id);
			return project.Check(view);
		}

		private static int Check(SteticProject project, string id, TextWriter output, TextWriter error)
		{
			int different = 0, failed = 0, total = 0;
			var ids = id != null ? new[] { id } : project.Document.Views.Select(v => v.Id).Concat(project.Document.SharedGroups.Select(g => g.GetAttribute("name"))).Concat(new[] { SteticProject.SharedFile }).ToArray();
			foreach(var name in ids) {
				total++;
				try {
					var check = Find(project, name);
					foreach(var warning in check.Warnings)
						error.WriteLine(warning);
					if(check.State == CodeState.Same)
						continue;
					different++;
					Print(check, output, id == null ? 8 : int.MaxValue);
				} catch(GenerationException ex) {
					failed++;
					error.WriteLine(ex.Message);
				}
			}
			output.WriteLine($"Checked: {total}, same: {total - different - failed}, different: {different}, errors: {failed}");
			return failed > 0 ? Failure : different > 0 ? HasDifferences : Success;
		}

		private static int Generate(SteticProject project, string id, TextWriter output, TextWriter error)
		{
			var check = Find(project, id);
			foreach(var warning in check.Warnings)
				error.WriteLine(warning);
			if(check.State == CodeState.Same) {
				output.WriteLine(id + ": the code already matches the markup");
				return Success;
			}
			project.Write(check);
			output.WriteLine(id + ": the code has been written");
			return Success;
		}

		private static void Print(ViewCheck check, TextWriter output, int limit)
		{
			output.WriteLine(check.Id + (check.State == CodeState.Missing ? ": the code file is missing" : ": differences: " + check.Differences.Count));
			foreach(var line in check.Differences.Take(limit))
				output.WriteLine("  " + line);
		}
	}
}

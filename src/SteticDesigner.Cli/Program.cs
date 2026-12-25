using System;
using System.IO;
using System.Linq;
using System.Text;
using SteticDesigner.Core;

namespace SteticDesigner.Cli
{
	public static class Program
	{
		public const int Success = 0;
		public const int HasDifferences = 1;
		public const int Failure = 2;

		private const string Usage = "stetic check <проект> [вид]              сверить код с разметкой, ничего не записывая\n"
			+ "stetic generate <проект> <вид> [--force]  создать код вида; --force заменяет отличающийся файл\n"
			+ "stetic snapshot <проект> <файл>           сохранить сведения о контролах\n"
			+ "Проект: каталог, gui.stetic или любой файл внутри проекта. Для общего файла вид называется generated.cs.\n"
			+ "Коды возврата: 0 — успешно, 1 — есть расхождения, 2 — ошибка.";

		public static int Main(string[] args)
		{
			Console.OutputEncoding = Encoding.UTF8;
			return Run(args, Console.Out, Console.Error, SteticProject.Open);
		}

		public static int Run(string[] args, TextWriter output, TextWriter error, Func<string, SteticProject> open)
		{
			bool force = args.Contains("--force");
			var values = args.Where(a => a != "--force").ToArray();
			if(values.Length < 2) {
				error.WriteLine(Usage);
				return Failure;
			}
			try {
				using(var project = open(values[1])) {
					foreach(var problem in project.Problems)
						error.WriteLine(problem);
					switch(values[0]) {
						case "check" when values.Length <= 3:
							return Check(project, values.Skip(2).FirstOrDefault(), output, error);
						case "generate" when values.Length == 3:
							return Generate(project, values[2], force, output, error);
						case "snapshot" when values.Length == 3:
							foreach(var view in project.Document.Views)
								ViewCodeGenerator.Generate(view.Element, project.Catalog);
							using(var writer = new StreamWriter(values[2], false, new UTF8Encoding(false)))
								project.Catalog.WriteSnapshot(writer);
							return Success;
					}
				}
			} catch(Exception ex) when(ex is IOException || ex is GenerationException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException) {
				error.WriteLine(ex.Message);
				return Failure;
			}
			error.WriteLine(Usage);
			return Failure;
		}

		private static ViewCheck Find(SteticProject project, string id)
		{
			if(id == SteticProject.SharedFile)
				return project.CheckShared();
			var view = project.Document.FindView(id) ?? throw new GenerationException("В gui.stetic нет вида " + id);
			return project.Check(view);
		}

		private static int Check(SteticProject project, string id, TextWriter output, TextWriter error)
		{
			int different = 0, failed = 0, total = 0;
			var ids = id != null ? new[] { id } : project.Document.Views.Select(v => v.Id).Concat(new[] { SteticProject.SharedFile }).ToArray();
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
			output.WriteLine($"Проверено: {total}, совпадает: {total - different - failed}, расходится: {different}, ошибок: {failed}");
			return failed > 0 ? Failure : different > 0 ? HasDifferences : Success;
		}

		private static int Generate(SteticProject project, string id, bool force, TextWriter output, TextWriter error)
		{
			var check = Find(project, id);
			foreach(var warning in check.Warnings)
				error.WriteLine(warning);
			if(check.State == CodeState.Same) {
				output.WriteLine(id + ": код уже соответствует разметке");
				return Success;
			}
			if(!project.Write(check, force)) {
				Print(check, output, int.MaxValue);
				error.WriteLine("Файл отличается от разметки и не изменён. Возможно, его правили руками. Чтобы заменить, добавьте --force.");
				return HasDifferences;
			}
			output.WriteLine(id + ": код записан");
			return Success;
		}

		private static void Print(ViewCheck check, TextWriter output, int limit)
		{
			output.WriteLine(check.Id + (check.State == CodeState.Missing ? ": файла с кодом нет" : ": отличий " + check.Differences.Count));
			foreach(var line in check.Differences.Take(limit))
				output.WriteLine("  " + line);
		}
	}
}

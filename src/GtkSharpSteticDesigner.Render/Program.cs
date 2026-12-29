using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Render
{
	/// <summary>Reads requests from standard input and answers with pictures to standard output.</summary>
	public static class Program
	{
		[STAThread]
		public static int Main()
		{
			// GTK# scales windows by whole numbers on screens with a scale above 100%. Its offscreen windows are then
			// painted at the screen scale in a buffer of unscaled size, so pictures come out broken. The designer shows
			// pictures in their own layout pixels, so scaling is off for the rendering process. The preview window is
			// painted on the screen, where scaling works, so it keeps it.
			if(Environment.GetEnvironmentVariable("STETIC_PREVIEW_WINDOW") != "1" && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GDK_SCALE")))
				Environment.SetEnvironmentVariable("GDK_SCALE", "1");
			if(!AppDomain.CurrentDomain.IsDefaultAppDomain())
				return Serve();
			// Shadow copy: the project libraries are not locked, so the project can be rebuilt while the designer is open
			var setup = new AppDomainSetup {
				ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
				ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile,
				ShadowCopyFiles = "true"
			};
			return AppDomain.CreateDomain("render", null, setup).ExecuteAssembly(typeof(Program).Assembly.Location);
		}

		private static int Serve()
		{
			var input = new BinaryReader(Console.OpenStandardInput());
			var output = new BinaryWriter(Console.OpenStandardOutput());
			// Controls may write to the console, and that must not get into the response
			Console.SetOut(TextWriter.Null);
			Gtk.Application.Init();
			// Projects of a solution are shown in turns
			var renderers = new Dictionary<string, ViewRenderer>(StringComparer.OrdinalIgnoreCase);
			var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
			while(true) {
				RenderRequest request;
				try {
					request = RenderRequest.Read(input);
				} catch(EndOfStreamException) {
					return 0;
				}
				RenderResult result;
				Gtk.Window preview = null;
				try {
					var current = File.GetLastWriteTimeUtc(request.SteticFile);
					if(!renderers.TryGetValue(request.SteticFile, out var renderer) || stamps[request.SteticFile] != current) {
						var document = SteticDocument.Load(request.SteticFile);
						if(renderer == null)
							renderers[request.SteticFile] = renderer = new ViewRenderer(new ControlLibrary(request.SteticFile, document, request.Libraries));
						renderer.Document = document;
						stamps[request.SteticFile] = current;
					}
					if(request.Preview.Length > 0) {
						preview = renderer.Preview(request, request.PreviewPicture, out result);
						if(!request.PreviewPicture && preview != null) {
							result.Write(output);
							// This process is the window: it ends when the window is closed
							Show(preview, request.PreviewLeft, input.BaseStream);
							return 0;
						}
						preview?.Destroy();
					} else
					result = request.IconSize.Length > 0 ? renderer.StockIcons(request.IconSize) : request.Describe.Length > 0 ? renderer.Describe(request.Describe) : renderer.Render(request);
				} catch(Exception ex) {
					result = new RenderResult { Error = (ex.GetBaseException()).Message };
				}
				result.Write(output);
			}
		}

		private static void Show(Gtk.Window window, int left, Stream input)
		{
			// The designer keeps the input open. It ends together with the designer, even if that one has crashed
			new Thread(() => {
				try {
					while(input.ReadByte() >= 0) { }
				} catch(IOException) {
				}
				Gtk.Application.Invoke((s, e) => Gtk.Application.Quit());
			}) { IsBackground = true }.Start();
			window.DeleteEvent += (s, e) => Gtk.Application.Quit();
			window.KeyPressEvent += (s, e) => {
				if(e.Event.Key == Gdk.Key.Escape)
					Gtk.Application.Quit();
			};
			if(left != int.MinValue)
				window.Move(left, 0);
			else
				window.Present();
			Gtk.Application.Run();
		}
	}

	/// <summary>The control libraries of the project.</summary>
	public sealed class ControlLibrary
	{
		private readonly List<Assembly> assemblies = new List<Assembly> { typeof(Gtk.Widget).Assembly };
		private readonly HashSet<Assembly> own = new HashSet<Assembly>();
		private readonly List<string> directories = new List<string>();
		private static readonly HashSet<string> shadowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private readonly Dictionary<string, Type> types = new Dictionary<string, Type>();

		private readonly string steticFile;
		private Dictionary<string, string> images = new Dictionary<string, string>();
		private DateTime projectStamp;

		public ControlLibrary(string steticFile, SteticDocument document, IReadOnlyList<string> libraries)
		{
			SteticFolder = Path.GetDirectoryName(steticFile);
			this.steticFile = steticFile;
			var problems = new List<string>();
			var files = libraries.Count > 0 ? libraries : SteticProject.FindLibraries(steticFile, document, problems);
			directories.AddRange(files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase));
			shadowed.UnionWith(directories);
			#pragma warning disable 618 // .NET Framework has no replacement for adding folders at run time
			AppDomain.CurrentDomain.SetShadowCopyPath(string.Join(";", shadowed));
			#pragma warning restore 618
			AppDomain.CurrentDomain.AssemblyResolve += (s, e) => Resolve(new AssemblyName(e.Name).Name);
			var internalNames = new HashSet<string>(document.Xml.SelectNodes("//widget-library[@internal='true']").OfType<System.Xml.XmlElement>()
				.Select(e => Path.GetFileName(e.GetAttribute("name").Replace('/', '\\'))), StringComparer.OrdinalIgnoreCase);
			foreach(var path in files) {
				try {
					var assembly = Assembly.LoadFrom(path);
					assemblies.Add(assembly);
					if(internalNames.Contains(Path.GetFileName(path)))
						own.Add(assembly);
				} catch(Exception ex) when(ex is IOException || ex is BadImageFormatException) {
					problems.Add("Library not loaded: " + path + ": " + ex.Message);
				}
			}
			Problems = problems;
		}

		public string SteticFolder { get; }
		public IReadOnlyList<string> Problems { get; }

		private Assembly Resolve(string name)
		{
			var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.Equals(name, StringComparison.OrdinalIgnoreCase));
			if(loaded != null)
				return loaded;
			var path = directories.SelectMany(d => new[] { ".dll", ".exe" }.Select(e => Path.Combine(d, name + e))).FirstOrDefault(File.Exists);
			return path == null ? null : Assembly.LoadFrom(path);
		}

		public Type Find(string name)
		{
			if(!types.TryGetValue(name, out var type))
				types[name] = type = assemblies.Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);
			return type;
		}

		/// <summary>Classes of the project itself are not created: their constructors expect a database and services.</summary>
		public bool IsOwn(Type type) => own.Contains(type.Assembly);

		/// <summary>Project files come first: a new picture is visible before the project is built.</summary>
		public Stream OpenResource(string name)
		{
			if(ProjectResources.FindProjectFile(steticFile) is string projectFile) {
				var stamp = File.GetLastWriteTimeUtc(projectFile);
				if(stamp != projectStamp) {
					projectStamp = stamp;
					images = new Dictionary<string, string>();
					try {
						foreach(var image in ProjectResources.Load(steticFile)?.Images ?? new ProjectImage[0])
							images[image.Name] = image.File;
					} catch(Exception ex) when(ex is IOException || ex is System.Xml.XmlException) {
						// The pictures of the built project are still available
						projectStamp = default;
					}
				}
				if(images.TryGetValue(name, out var file) && File.Exists(file))
					return File.OpenRead(file);
			}
			return assemblies.Skip(1).Select(a => a.GetManifestResourceStream(name)).FirstOrDefault(s => s != null);
		}
	}
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Rendering with the standard controls.</summary>
	public class RenderTests
	{
		private TempProject project;
		private RenderClient client;

		[OneTimeSetUp]
		public void SetUp()
		{
			project = new TempProject();
			client = new RenderClient(Paths.Renderer);
		}

		[OneTimeTearDown]
		public void TearDown()
		{
			client.Dispose();
			project.Dispose();
		}

		private static string W(string type, string id, string content = "") => "<widget class=\"" + type + "\" id=\"" + id + "\">" + content + "</widget>";
		private static string C(string widget, string packing = "") => "<child>" + widget + "<packing>" + packing + "</packing></child>";
		private static string P(string name, string value) => "<property name=\"" + name + "\">" + value + "</property>";

		private RenderResult Render(string content, string reveal = "", bool showHidden = false, string other = "", string size = "300 200")
		{
			File.WriteAllText(project.File("gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\" design-size=\"" + size + "\">" + content + "</widget>" + other + "</stetic-interface>");
			var result = client.Render(new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V", Reveal = reveal, ShowHidden = showHidden });
			Assert.That(result.Error, Is.Empty);
			return result;
		}

		private static ElementBounds Of(RenderResult result, string id) => result.Elements.Single(e => e.Id == id);

		[Test]
		public void NewProjectPictureIsDrawnBeforeBuild()
		{
			using(var project = new TempProject()) {
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\" design-size=\"100 100\">"
					+ C(W("Gtk.ToggleButton", "x", P("Type", "TextAndIcon") + P("Icon", "resource:My.icons.red.png") + P("Label", ""))) + "</widget></stetic-interface>");
				File.WriteAllText(Path.Combine(project.Root, "My.csproj"), "<Project></Project>");
				using(var client = new RenderClient(Paths.Renderer)) {
					var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V" };
					Assert.That(client.Render(request).Problems.Single(), Does.Contain("Picture not found"));
					string picture = Path.Combine(project.Root, "red.tmp.png");
					File.WriteAllBytes(picture, ProjectResourcesTests.Png);
					Directory.CreateDirectory(Path.Combine(project.Root, "icons"));
					File.Move(picture, Path.Combine(project.Root, "icons", "red.png"));
					ProjectResources.Load(project.File("gui.stetic")).Add(Path.Combine(project.Root, "icons", "red.png"), "icons");
					var result = client.Render(request);
					Assert.That(result.Error, Is.Empty);
					Assert.That(result.Problems, Is.Empty);
				}
			}
		}

		[Test]
		public void StockIconsAreReturnedInRequestedSize()
		{
			using(var project = new TempProject())
			using(var client = new RenderClient(Paths.Renderer)) {
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface />");
				var result = client.Render(new RenderRequest { SteticFile = project.File("gui.stetic"), View = "", IconSize = "Dialog" });
				Assert.That(result.Error, Is.Empty);
				Assert.That(result.Icons.Count, Is.GreaterThan(50));
				var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(result.Icons["gtk-add"]), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
				Assert.That(frame.PixelWidth, Is.EqualTo(48));
			}
		}

		/// <summary>A picture of this size takes 2 MB, and every one used to stay in the 32-bit rendering process.</summary>
		[Test]
		public void PicturesDoNotStayInTheRenderingProcess()
		{
			long Memory()
			{
				var process = (System.Diagnostics.Process)typeof(RenderClient).GetField("process", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(client);
				process.Refresh();
				return process.PrivateMemorySize64 / 1024 / 1024;
			}
			void Draw(int times)
			{
				File.WriteAllText(project.File("gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\" design-size=\"1000 700\">" + C(W("Gtk.Label", "l", P("LabelProp", "Text"))) + "</widget></stetic-interface>");
				for(int i = 0; i < times; i++) {
					var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V" };
					if(i % 2 == 1) {
						request.Preview = PreviewSets.Usual;
						request.PreviewPicture = true;
					}
					Assert.That(client.Render(request).Error, Is.Empty);
				}
			}

			Draw(40);
			long before = Memory();
			Draw(100);
			Assert.That(Memory() - before, Is.LessThan(60), "MB, a hundred kept pictures take about 200");
		}

		[Test]
		public void PictureIsNotSmallerThanItsContents()
		{
			var result = Render(C(W("Gtk.Button", "x", P("WidthRequest", "555") + P("HeightRequest", "444"))), size: "10 10");
			Assert.That(new[] { result.Width, result.Height, result.MinWidth, result.MinHeight }, Is.EqualTo(new[] { 555, 444, 555, 444 }));
		}

		[Test]
		public void PictureHasDesignSizeAndContent()
		{
			var result = Render(C(W("Gtk.Label", "l", P("LabelProp", "Text"))));
			Assert.That(new[] { result.Width, result.Height }, Is.EqualTo(new[] { 300, 200 }));
			using(var bitmap = new Bitmap(new MemoryStream(result.Png))) {
				Assert.That(new[] { bitmap.Width, bitmap.Height }, Is.EqualTo(new[] { 300, 200 }));
				var colors = Enumerable.Range(0, 300 * 200).Select(i => bitmap.GetPixel(i % 300, i / 300).ToArgb()).Distinct().Count();
				Assert.That(colors, Is.GreaterThan(1), "the picture is empty");
			}
		}

		[Test]
		public void CoordinatesFollowPacking()
		{
			var result = Render(C(W("Gtk.HBox", "box", P("BorderWidth", "10") + P("Spacing", "6")
				+ C(W("Gtk.Button", "a", P("WidthRequest", "50")), P("Expand", "False") + P("Fill", "False"))
				+ C(W("Gtk.Button", "b"), P("Position", "1")))));
			var a = Of(result, "a");
			var b = Of(result, "b");
			Assert.That(new[] { a.X, a.Y, a.Width, a.Height }, Is.EqualTo(new[] { 10, 10, 50, 180 }));
			Assert.That(new[] { b.X, b.Width }, Is.EqualTo(new[] { 66, 224 }));
			Assert.That(result.ElementAt(12, 12), Is.EqualTo("a"));
			Assert.That(result.ElementAt(2, 2), Is.EqualTo("box"));
		}

		[Test]
		public void LargeContentEnlargesPicture() =>
			Assert.That(Render(C(W("Gtk.Button", "b", P("WidthRequest", "900")))).Width, Is.EqualTo(900));

		[Test]
		public void HiddenElementIsShownOnDemand()
		{
			string content = C(W("Gtk.VBox", "box", C(W("Gtk.Button", "x", P("Visible", "False")))));
			Assert.That(Render(content).Elements.Select(e => e.Id), Does.Not.Contain("x"));
			Assert.That(Render(content, showHidden: true).Elements.Select(e => e.Id), Does.Contain("x"));
		}

		[Test]
		public void RevealOpensNotebookPage()
		{
			string content = C(W("Gtk.Notebook", "n", P("CurrentPage", "0") + C(W("Gtk.Button", "first")) + C(W("Gtk.Label", "t1"), P("type", "tab"))
				+ C(W("Gtk.VBox", "second", C(W("Gtk.Button", "deep")))) + C(W("Gtk.Label", "t2"), P("type", "tab"))));
			Assert.That(Render(content).Elements.Select(e => e.Id), Does.Contain("first").And.Not.Contain("deep"));
			Assert.That(Render(content, "deep").Elements.Select(e => e.Id), Does.Contain("deep").And.Not.Contain("first"));
			Assert.That(Render(content, "t2").Elements.Select(e => e.Id), Does.Contain("deep"));
		}

		[Test]
		public void RevealScrollsToElement()
		{
			string content = C(W("Gtk.ScrolledWindow", "s", C(W("Gtk.Viewport", "v", C(W("Gtk.VBox", "box",
				C(W("Gtk.Button", "top", P("HeightRequest", "500"))) + C(W("Gtk.Button", "bottom", P("HeightRequest", "50")))))))));
			Assert.That(Render(content).Elements.Select(e => e.Id), Does.Contain("top").And.Not.Contain("bottom"));
			var bottom = Of(Render(content, "bottom"), "bottom");
			Assert.That(bottom.Height, Is.EqualTo(50));
			Assert.That(bottom.Y + bottom.Height, Is.LessThanOrEqualTo(200));
		}

		[Test]
		public void NestedViewIsDrawnFromItsMarkup()
		{
			var result = Render(C(W("My.Inner", "inner")), other: "<widget class=\"Gtk.Bin\" id=\"My.Inner\" design-size=\"10 10\">" + C(W("Gtk.Button", "hiddenInside", P("WidthRequest", "555"))) + "</widget>");
			Assert.That(result.Problems, Is.Empty);
			Assert.That(result.Width, Is.EqualTo(555));
			Assert.That(result.Elements.Select(e => e.Id), Is.EqualTo(new[] { "V", "inner" }));
		}

		[Test]
		public void SelfNestedViewDoesNotHang() => Assert.That(Render(C(W("V", "again"))).Problems, Is.Not.Empty);

		[Test]
		public void UnknownControlBecomesPlaceholder()
		{
			var result = Render(C(W("No.Such.Control", "x")));
			Assert.That(result.Problems.Single(), Does.Contain("No.Such.Control"));
			Assert.That(result.Elements.Select(e => e.Id), Does.Contain("x"));
		}

		[Test]
		public void BadValueDoesNotBreakView() =>
			Assert.That(Render(C(W("Gtk.Entry", "x", P("MaxLength", "many")))).Problems.Single(), Does.Contain("MaxLength"));

		[Test]
		public void UnsavedMarkupIsDrawn()
		{
			Render(C(W("Gtk.Button", "old")));
			var result = client.Render(new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V", Markup = "<widget class=\"Gtk.Bin\" id=\"V\">" + C(W("Gtk.Button", "fresh")) + "</widget>" });
			Assert.That(result.Elements.Select(e => e.Id), Does.Contain("fresh"));
		}

		[Test]
		public void FailureIsReportedAndNextRequestWorks()
		{
			var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "Missing" };
			Render("");
			Assert.That(client.Render(request).Error, Does.Contain("Missing"));
			client.Restart();
			Render(C(W("Gtk.Button", "x")));
		}

		/// <summary>The project must build while the designer is open.</summary>
		[Test]
		public void LoadedLibraryCanBeReplaced()
		{
			using(var other = new TempProject())
			using(var renderer = new RenderClient(Paths.Renderer)) {
				string library = other.File("Controls.dll");
				File.Copy(typeof(TestAttribute).Assembly.Location, library);
				File.WriteAllText(other.File("gui.stetic"), "<stetic-interface><import><widget-library name=\"Controls.dll\" /></import><widget class=\"Gtk.Bin\" id=\"V\">"
					+ C(W("NUnit.Framework.TestAttribute", "x")) + "</widget></stetic-interface>");
				var result = renderer.Render(new RenderRequest { SteticFile = other.File("gui.stetic"), View = "V" });
				Assert.That(result.Error, Is.Empty);
				Assert.That(result.Problems.Single(), Does.Contain("Stub").And.Not.Contain("not found"), "the library must be loaded");
				File.Delete(library);
				Assert.That(File.Exists(library), Is.False);
			}
		}

		/// <summary>GTK takes the scale from this variable before the scale of the screen, so the tests do not depend on the screen.</summary>
		private static T WithScale<T>(string scale, Func<T> action)
		{
			string previous = Environment.GetEnvironmentVariable("GDK_SCALE");
			Environment.SetEnvironmentVariable("GDK_SCALE", scale);
			try {
				return action();
			} finally {
				Environment.SetEnvironmentVariable("GDK_SCALE", previous);
			}
		}

		[TestCase("view")]
		[TestCase("preview")]
		[TestCase("icon")]
		public void PictureDoesNotDependOnTheScreenScale(string kind)
		{
			File.WriteAllText(project.File("gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\" design-size=\"300 200\">" + C(W("Gtk.Button", "x", P("Label", "Text"))) + "</widget></stetic-interface>");
			byte[] Picture(string scale) => WithScale(scale, () => {
				using(var renderer = new RenderClient(Paths.Renderer)) {
					var request = new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V" };
					if(kind == "preview") {
						request.Preview = PreviewSets.Usual;
						request.PreviewPicture = true;
					} else if(kind == "icon")
						request.IconSize = "Dialog";
					var result = renderer.Render(request);
					Assert.That(result.Error, Is.Empty);
					return kind == "icon" ? result.Icons["gtk-add"] : result.Png;
				}
			});

			var usual = Picture("1");
			Assert.That(usual, Is.Not.Empty);
			Assert.That(Picture("2"), Is.EqualTo(usual), "scale 2");
			Assert.That(Picture(null), Is.EqualTo(usual), "the scale of the screen");
		}

		[System.Runtime.InteropServices.DllImport("user32.dll")]
		private static extern bool GetWindowRect(IntPtr window, int[] edges);

		[Test]
		public void PreviewWindowKeepsTheScreenScale()
		{
			File.WriteAllText(project.File("gui.stetic"), "<stetic-interface><widget class=\"Gtk.Bin\" id=\"V\" design-size=\"300 200\">" + C(W("Gtk.Button", "x")) + "</widget></stetic-interface>");
			int Width(string scale) => WithScale(scale, () => {
				using(var preview = new PreviewProcess()) {
					// Far to the left of the screen, so that nothing appears while the tests run
					Assert.That(preview.Show(Paths.Renderer, new RenderRequest { SteticFile = project.File("gui.stetic"), View = "V", Preview = PreviewSets.Usual, PreviewLeft = -20000 }), Is.Empty);
					var process = (System.Diagnostics.Process)typeof(PreviewProcess).GetField("process", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(preview);
					Assert.That(() => { process.Refresh(); return process.MainWindowHandle; }, Is.Not.EqualTo(IntPtr.Zero).After(10000, 50));
					var edges = new int[4];
					Assert.That(GetWindowRect(process.MainWindowHandle, edges), Is.True);
					return edges[2] - edges[0];
				}
			});

			Assert.That(Width("2"), Is.GreaterThan(Width("1") * 1.5));
		}

		/// <summary>Windows marks files from an unpacked download, and .NET refuses to load such libraries by default.</summary>
		[Test]
		public void DownloadedLibraryIsLoaded()
		{
			using(var other = new TempProject())
			using(var renderer = new RenderClient(Paths.Renderer)) {
				string library = other.File("Controls.dll");
				File.Copy(typeof(TestAttribute).Assembly.Location, library);
				File.WriteAllText(@"\\?\" + library + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
				File.WriteAllText(other.File("gui.stetic"), "<stetic-interface><import><widget-library name=\"Controls.dll\" /></import><widget class=\"Gtk.Bin\" id=\"V\" /></stetic-interface>");
				var result = renderer.Render(new RenderRequest { SteticFile = other.File("gui.stetic"), View = "V" });
				Assert.That(result.Error, Is.Empty);
				Assert.That(result.Problems, Is.Empty);
			}
		}

		[Test]
		public void BrokenProcessIsReported()
		{
			using(var broken = new RenderClient(Path.Combine(Environment.SystemDirectory, "whoami.exe")))
				Assert.That(broken.Render(new RenderRequest { SteticFile = "x", View = "x" }).Error, Is.Not.Empty);
		}
	}
}

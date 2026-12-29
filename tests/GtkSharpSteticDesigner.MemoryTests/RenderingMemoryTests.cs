using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>The rendering process. It is not restarted here, that would hide what it loses.</summary>
	public class RenderingMemoryTests
	{
		/// <summary>Kilobytes per picture. A lost picture of the small size alone takes 230.</summary>
		private const double Limit = 10;
		/// <summary>In a short run the collections of garbage are seen too.</summary>
		private static double AllowedMemory => Measurement.IsFull ? Limit : 60;

		private string folder;
		private RenderClient client;
		private int first;

		private string Stetic => Path.Combine(folder, "gtk-gui", "gui.stetic");

		[SetUp]
		public void SetUp()
		{
			folder = Path.Combine(Path.GetTempPath(), "stetic-memory-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path.GetDirectoryName(Stetic));
			client = new RenderClient(Paths.Renderer) { MemoryLimit = long.MaxValue };
			first = 0;
		}

		[TearDown]
		public void TearDown()
		{
			client.Dispose();
			Directory.Delete(folder, true);
		}

		internal static Process ProcessOf(RenderClient client) => (Process)typeof(RenderClient).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client);

		private Process Renderer()
		{
			var process = ProcessOf(client);
			Assert.That(first == 0 || first == process.Id, "the rendering process was started again");
			first = process.Id;
			return process;
		}

		private void Write(params string[] views) => File.WriteAllText(Stetic, Markup.File(string.Join("", views)));

		private RenderResult Render(string view, Action<RenderRequest> change = null)
		{
			var request = new RenderRequest { SteticFile = Stetic, View = view };
			change?.Invoke(request);
			var result = client.Render(request);
			Assert.That(result.Error, Is.Empty);
			return result;
		}

		[TestCase(300, 200)]
		[TestCase(1000, 700)]
		public void A1Views(int width, int height)
		{
			Write(Markup.View("V", Markup.Large(12), width, height));
			Assert.That(Render("V").Problems, Is.Empty);
			var measured = Measurement.Run("A1 " + width + "x" + height, Measurement.Repeats(150, 1000), i => Render("V"), Renderer);
			measured.AssertMemory(AllowedMemory);
			measured.AssertObjects();
		}

		[Test]
		public void A1OpenMenu()
		{
			Write(Markup.WithMenu("V"));
			Assert.That(Render("V", r => r.Reveal = "menubar1#0.0").Elements.Any(e => e.Id == "menubar1#0.0"), "the menu is open");
			var measured = Measurement.Run("A1 open menu", Measurement.Repeats(150, 1000), i => Render("V", r => r.Reveal = "menubar1#0.0"), Renderer);
			measured.AssertMemory(AllowedMemory);
			measured.AssertObjects();
		}

		[Test]
		public void A1PreviewData()
		{
			Write(Markup.View("V", Markup.Data));
			var measured = Measurement.Run("A1 preview data", Measurement.Repeats(150, 1000), i => Render("V", r => {
				r.Preview = PreviewSets.All[i % PreviewSets.All.Count];
				r.PreviewPicture = true;
			}), Renderer);
			measured.AssertMemory(AllowedMemory);
			measured.AssertObjects();
		}

		[Test]
		public void A2StockIcons()
		{
			Write(Markup.View("V", Markup.Icons(20)));
			Assert.That(Render("V").Problems, Is.Empty);
			var measured = Measurement.Run("A2 20 stock icons", Measurement.Repeats(150, 1000), i => Render("V"), Renderer);
			measured.AssertMemory(AllowedMemory);
			measured.AssertObjects();
		}

		/// <summary>These requests draw nothing, so the messages of GTK are handled only with the next picture.</summary>
		[Test]
		public void A3IconsAndDefaults()
		{
			Measurement.OnlyFull();
			Write(Markup.View("V", Markup.Large(12)));
			var types = new[] { "Gtk.Entry", "Gtk.Button", "Gtk.TreeView", "Gtk.ComboBox", "Gtk.Notebook" };
			void Ask(int i)
			{
				Render("", r => r.IconSize = i % 2 == 0 ? "Dialog" : "Menu");
				Render("", r => r.Describe = types[i % types.Length]);
			}
			var measured = Measurement.Run("A3 icons and default values", 500, Ask, Renderer);
			Render("V");
			Thread.Sleep(5000);
			Render("V");
			measured.Add(Sample.Of(Renderer(), 501, false));
			measured.Report();
			Assert.That(measured.Last.Private - measured.First.Private, Is.LessThan(20 * 1024), "KB more than after the warm-up");
			measured.AssertObjects();
		}

		[Test]
		public void A4Problems()
		{
			Measurement.OnlyFull();
			var views = new[] {
				Markup.View("Unknown", Markup.Widget("No.Such.Class", "x")),
				Markup.View("Values", Markup.Widget("Gtk.VBox", "box", Markup.Property("Spacing", "many") + Markup.Child(Markup.Widget("Gtk.Image", "image", Markup.Property("Pixbuf", "stock:no-such-icon Menu"))) + Markup.Child(Markup.Widget("Gtk.Label", "text", Markup.Property("Justify", "Nowhere"))))),
				Markup.View("Loop", Markup.Widget("Loop", "inside"))
			};
			Write(views);
			var ids = new[] { "Unknown", "Values", "Loop" };
			foreach(var id in ids)
				Assert.That(Render(id).Problems, Is.Not.Empty, id);
			var measured = Measurement.Run("A4 problems", 500, i => {
				Render(ids[i % ids.Length]);
				Assert.That(client.Render(new RenderRequest { SteticFile = Stetic, View = "Missing", Preview = PreviewSets.Usual, PreviewPicture = true }).Error, Is.Not.Empty);
				// An error in the middle of building the window
				Assert.That(client.Render(new RenderRequest { SteticFile = Stetic, View = "V", Markup = "<widget class=\"Gtk.Bin\" id=\"V\"><child><widget id=\"x\" class=\"Broken\" /></child></widget>", Preview = PreviewSets.Usual, PreviewPicture = true,
					ChangedViews = new Dictionary<string, string> { ["Broken"] = "<not xml" } }).Error, Is.Not.Empty);
			}, Renderer);
			measured.AssertMemory(30);
			measured.AssertObjects();
		}
	}
}

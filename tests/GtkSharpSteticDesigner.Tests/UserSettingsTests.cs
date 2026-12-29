using System.IO;
using System.Linq;
using System.Windows;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	public class UserSettingsTests
	{
		private TempProject temp;
		private string file;

		[SetUp]
		public void SetUp()
		{
			temp = new TempProject();
			file = Path.Combine(temp.Root, @"New folder\settings.xml");
		}

		[TearDown]
		public void TearDown() => temp.Dispose();

		private string Saved() => string.Join(" ", new UserSettings(file).RecentProjects.Select(p => p.Path));

		[Test]
		public void LastOpenedGoesFirstWithoutRepeats()
		{
			var settings = new UserSettings(file);
			Assert.That(settings.RecentProjects, Is.Empty);
			Assert.That(File.Exists(file), Is.False, "nothing is written until something is opened");
			settings.Remember(@"C:\a.sln");
			settings.Remember(@"C:\b.sln");
			settings.Remember(@"C:\A.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\A.sln C:\b.sln"));
			settings.Forget(@"c:\a.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\b.sln"));
			for(int i = 0; i < 30; i++)
				settings.Remember(@"C:\" + i + ".sln");
			Assert.That(new UserSettings(file).RecentProjects.Count, Is.EqualTo(20));
			Assert.That(new UserSettings(file).RecentProjects[0].Path, Is.EqualTo(@"C:\29.sln"));
		}

		[Test]
		public void TwoDesignersShareTheList()
		{
			UserSettings first = new UserSettings(file), second = new UserSettings(file);
			first.Remember(@"C:\a.sln");
			second.Remember(@"C:\b.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\b.sln C:\a.sln"));
		}

		[Test]
		public void FlagsAreKeptNextToTheList()
		{
			UserSettings first = new UserSettings(file), second = new UserSettings(file);
			Assert.That(first.ShowHidden || first.ShowAllProperties, Is.False);
			Assert.That(first.ShowEmpty);
			Assert.That(first.ShowNamespaces);
			Assert.That(first.CompareWithCommit, Is.False, "changes are shown since the last save at first");
			first.SetShowEmpty(false);
			first.SetShowNamespaces(false);
			first.SetShowHidden(true);
			second.Remember(@"C:\a.sln");
			second.SetShowAllProperties(true);
			var saved = new UserSettings(file);
			Assert.That(saved.ShowHidden && saved.ShowAllProperties && !saved.ShowEmpty && !saved.ShowNamespaces);
			Assert.That(Saved(), Is.EqualTo(@"C:\a.sln"));
			saved.SetShowHidden(false);
			Assert.That(new UserSettings(file).ShowHidden, Is.False);
			File.WriteAllText(file, "<settings><show-hidden-elements>maybe</show-hidden-elements><show-empty-slots>maybe</show-empty-slots></settings>");
			Assert.That(new UserSettings(file).ShowHidden, Is.False);
			Assert.That(new UserSettings(file).ShowEmpty);
		}

		[Test]
		public void PlacementIsKept()
		{
			var settings = new UserSettings(file);
			Assert.That(settings.IsMaximized && settings.WindowBounds == null, "maximized at the first start");
			settings.SetPlacement(false, new Rect(-10.5, 20, 900, 600.25));
			settings = new UserSettings(file);
			Assert.That(settings.IsMaximized, Is.False);
			Assert.That(settings.WindowBounds, Is.EqualTo(new Rect(-10.5, 20, 900, 600.25)));
			settings.SetPlacement(true, null);
			settings = new UserSettings(file);
			Assert.That(settings.IsMaximized);
			Assert.That(settings.WindowBounds, Is.EqualTo(new Rect(-10.5, 20, 900, 600.25)), "the size to return to");
			foreach(var wrong in new[] { "<window />", "<window maximized='x' left='1' top='1' width='-5' height='5' />", "<window left='1' top='1' width='NaN' height='5' />" }) {
				File.WriteAllText(file, "<settings>" + wrong + "</settings>");
				settings = new UserSettings(file);
				Assert.That(settings.IsMaximized && settings.WindowBounds == null, wrong);
			}
		}

		[TestCase(100, 100, true)]
		[TestCase(-1000, 100, true)]
		[TestCase(-1150, 100, false)]
		[TestCase(3000, 100, false)]
		[TestCase(100, -500, false)]
		[TestCase(100, 1075, false)]
		public void WindowOutsideOfTheScreenIsNotReachable(double left, double top, bool expected) =>
			Assert.That(MainWindow.IsReachable(new Rect(left, top, 1200, 800), new Rect(0, 0, 1920, 1080)), Is.EqualTo(expected));

		[Test]
		public void OtherSettingsAreKept()
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, "<settings><future value=\"1\" /><recent-projects><project path=\"C:\\a.sln\" /><project /><project path=\"&lt;bad&gt;\" /></recent-projects></settings>");
			new UserSettings(file).Remember(@"C:\b.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\b.sln C:\a.sln"));
			Assert.That(File.ReadAllText(file), Does.Contain("<future value=\"1\" />"));
		}

		[Test]
		public void MarkupInTheListIsReplacedWithItsProject()
		{
			string app = Path.Combine(Path.GetDirectoryName(file), "App"), stetic = Path.Combine(app, "gtk-gui", "gui.stetic"), project = Path.Combine(app, "App.csproj");
			Directory.CreateDirectory(Path.GetDirectoryName(stetic));
			File.WriteAllText(stetic, "");
			new UserSettings(file).Remember(project);
			new UserSettings(file).Remember(stetic);
			Assert.That(Saved(), Is.EqualTo(stetic + " " + project), "there is no project yet");
			File.WriteAllText(project, "");
			Assert.That(Saved(), Is.EqualTo(project));
		}

		[Test]
		public void SettingsOfTheFormerNameAreTakenOverOnce()
		{
			string folder = Path.GetDirectoryName(file), old = Path.Combine(folder, "SteticDesigner", "settings.xml");
			Assert.That(File.Exists(UserSettings.FileIn(folder)), Is.False);
			new UserSettings(old).Remember(@"C:\a.sln");
			string found = UserSettings.FileIn(folder);
			Assert.That(found, Is.EqualTo(Path.Combine(folder, "GtkSharpSteticDesigner", "settings.xml")));
			new UserSettings(found).Remember(@"C:\b.sln");
			Assert.That(new UserSettings(UserSettings.FileIn(folder)).RecentProjects.Select(p => p.Path), Is.EqualTo(new[] { @"C:\b.sln", @"C:\a.sln" }));
			Assert.That(new UserSettings(old).RecentProjects.Select(p => p.Path), Is.EqualTo(new[] { @"C:\a.sln" }), "the old file is only read");
		}

		/// <summary>Windows shows this icon for the file, and WPF for the windows that have no icon of their own.</summary>
		[Test]
		public void ProgramHasItsIcon()
		{
			using(var icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(MainWindow).Assembly.Location))
			using(var bitmap = icon.ToBitmap()) {
				var colors = Enumerable.Range(0, bitmap.Width * bitmap.Height).Select(i => bitmap.GetPixel(i % bitmap.Width, i / bitmap.Width)).ToList();
				Assert.That(colors.Contains(System.Drawing.Color.FromArgb(0x1D, 0x3F, 0x72)), "the frame of the window");
				Assert.That(colors.Contains(System.Drawing.Color.FromArgb(0x2F, 0x7D, 0xE1)), "the selected button");
			}
		}

		[Test]
		public void AgentsAreRegisteredUnderTheSameName()
		{
			Assert.That(AgentServer.Name, Is.EqualTo("gtksharp-stetic-designer"));
			Assert.That(AgentServer.DefaultFolder, Does.EndWith(@"\GtkSharpSteticDesigner\mcp"));
		}

		[Test]
		public void DamagedFileDoesNotStopTheProgram()
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, "<settings><rec");
			Assert.That(Saved(), Is.Empty);
			new UserSettings(file).Remember(@"C:\a.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\a.sln"));
			Assert.That(File.ReadAllText(file + ".bak"), Is.EqualTo("<settings><rec"));
		}

		[Test]
		public void NamesTellProjectsApart()
		{
			Assert.That(new RecentProject(@"C:\Work\App\gtk-gui\gui.stetic").Name, Is.EqualTo("App"));
			Assert.That(new RecentProject(@"C:\Work\App\gui.stetic").Name, Is.EqualTo("App"));
			Assert.That(new RecentProject(@"C:\Work\All.sln").Name, Is.EqualTo("All.sln"));
		}

		[Test]
		public void WithoutFileNothingIsWritten()
		{
			var settings = new UserSettings();
			settings.Remember(@"C:\a.sln");
			settings.Remember(@"C:\b.sln");
			Assert.That(settings.RecentProjects.Select(p => p.Path), Is.EqualTo(new[] { @"C:\b.sln", @"C:\a.sln" }));
		}
	}
}

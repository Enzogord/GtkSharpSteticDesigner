using System.IO;
using System.Linq;
using NUnit.Framework;
using SteticDesigner.App;

namespace SteticDesigner.Tests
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
		public void OtherSettingsAreKept()
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllText(file, "<settings><future value=\"1\" /><recent-projects><project path=\"C:\\a.sln\" /><project /><project path=\"&lt;bad&gt;\" /></recent-projects></settings>");
			new UserSettings(file).Remember(@"C:\b.sln");
			Assert.That(Saved(), Is.EqualTo(@"C:\b.sln C:\a.sln"));
			Assert.That(File.ReadAllText(file), Does.Contain("<future value=\"1\" />"));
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

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;

namespace GtkSharpSteticDesigner.Tests
{
	public class AboutTests
	{
		[Test]
		public void EveryPackageIsListed()
		{
			var folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while(!File.Exists(Path.Combine(folder.FullName, "GtkSharpSteticDesigner.sln")))
				folder = folder.Parent;
			var packages = Directory.GetFiles(Path.Combine(folder.FullName, "src"), "*.csproj", SearchOption.AllDirectories)
				.SelectMany(f => Regex.Matches(File.ReadAllText(f), "<PackageReference Include=\"([^\"]+)\" Version=\"([^\"]+)\"").Cast<Match>())
				.Select(m => m.Groups[1].Value + " " + m.Groups[2].Value).Distinct().ToList();
			Assert.That(packages, Is.Not.Empty);
			Assert.That(packages, Is.SubsetOf(AboutWindow.All.Select(c => c.Name)));
		}

		/// <summary>Explorer shows it in the properties of the file.</summary>
		[TestCase("GtkSharpSteticDesigner.exe")]
		[TestCase("GtkSharpSteticDesigner.Core.dll")]
		[TestCase("stetic.exe")]
		[TestCase("stetic-mcp.exe")]
		public void FilesAreMarkedAsBeta(string file) =>
			Assert.That(FileVersionInfo.GetVersionInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, file)).ProductVersion, Is.EqualTo("0.1-beta"));

#if !DEBUG
		/// <summary>What is published must not tell where it was built.</summary>
		[TestCase("App", "GtkSharpSteticDesigner.exe")]
		[TestCase("Core", "GtkSharpSteticDesigner.Core.dll")]
		[TestCase("Cli", "stetic.exe")]
		[TestCase("Mcp", "stetic-mcp.exe")]
		[TestCase("Render", "stetic-render.exe")]
		[TestCase("Rename", "stetic-rename.exe")]
		public void PublishedFilesHaveNoLocalPaths(string project, string file)
		{
			var bytes = File.ReadAllBytes(Paths.Program(project, file));
			foreach(var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
				Assert.That(Encoding.GetEncoding(28591).GetString(bytes).IndexOf(Encoding.GetEncoding(28591).GetString(encoding.GetBytes(Paths.Repository)), StringComparison.OrdinalIgnoreCase), Is.EqualTo(-1));
		}
#endif

		[TestCase("0.1-beta", "0.1 Beta", true)]
		[TestCase("0.2-beta.3", "0.2 Beta 3", true)]
		[TestCase("1.0", "1.0", false)]
		public void VersionIsWrittenForPeople(string version, string text, bool isBeta)
		{
			var shown = new ProductVersion(version);
			Assert.That(shown.Text, Is.EqualTo(text));
			Assert.That(shown.IsBeta, Is.EqualTo(isBeta));
			Assert.That(shown.Title, Is.EqualTo("GtkSharpSteticDesigner" + (isBeta ? " Beta" : "")));
		}

		[Test, Apartment(ApartmentState.STA)]
		public void WindowShowsVersionsAndOpensLicenses()
		{
			var window = new AboutWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
			window.Show();
			try {
				WindowPicture.Wait(Task.Delay(300));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "about.png"));
				Assert.That(window.VersionText.Text, Is.EqualTo("Version 0.1 Beta"));
				Assert.That(window.BetaText.IsVisible, Is.True);
				Assert.That(window.GtkText.Text, Does.Contain("2.12"));
				string opened = null;
				window.OpenFolder = f => opened = f;
				window.LicensesButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				Assert.That(Directory.GetFiles(opened, "*.txt"), Has.Length.GreaterThanOrEqualTo(3));
			} finally {
				window.Close();
			}
		}
	}
}

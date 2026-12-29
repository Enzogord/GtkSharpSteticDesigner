using System;
using System.IO;
using System.Linq;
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

		[Test, Apartment(ApartmentState.STA)]
		public void WindowShowsVersionsAndOpensLicenses()
		{
			var window = new AboutWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
			window.Show();
			try {
				WindowPicture.Wait(Task.Delay(300));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "about.png"));
				Assert.That(window.VersionText.Text, Is.EqualTo("Version 0.1"));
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

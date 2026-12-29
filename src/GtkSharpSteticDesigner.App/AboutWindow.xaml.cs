using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Something the designer is made of and its license.</summary>
	public sealed class Component
	{
		public Component(string name, string use, string license = "MIT")
		{
			Name = name;
			Use = use;
			License = license;
		}

		public string Name { get; }
		public string Use { get; }
		public string License { get; }
	}

	public partial class AboutWindow : Window
	{
		/// <summary>The packages of the projects are listed with their versions, a test compares them.</summary>
		internal static readonly IReadOnlyList<Component> All = new[] {
			new Component("AvalonEdit 6.3.1.120", "Highlighting of markup and code"),
			new Component("Microsoft.CodeAnalysis.CSharp.Workspaces 4.14.0", "Roslyn, the C# compiler: renaming and event handlers"),
			new Component("System.Reflection.MetadataLoadContext 8.0.0", "Reading the controls of libraries without running them"),
			new Component("Humanizer, System.*, Microsoft.Bcl.*", "Libraries that the ones above need"),
			new Component("Stetic (MonoDevelop)", "The generated code and its templates follow it")
		};

		public AboutWindow()
		{
			InitializeComponent();
			VersionText.Text = "Version " + ProductVersion.Current.Text;
			BetaText.Visibility = ProductVersion.Current.IsBeta ? Visibility.Visible : Visibility.Collapsed;
			Components.ItemsSource = All;
			string installed = InstalledGtk();
			GtkText.Text = installed == null ? "GTK# is not found on this computer." : "Installed on this computer: " + installed + ".";
		}

		/// <summary>The version the installer of GTK# has recorded.</summary>
		private static string InstalledGtk()
		{
			using(var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
			using(var key = hive.OpenSubKey(@"SOFTWARE\Xamarin\GtkSharp\Version"))
				return key?.GetValue(null) as string;
		}

		internal static string LicenseFolder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "licenses");

		/// <summary>Replaced in tests.</summary>
		internal Action<string> OpenFolder = folder => System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"")?.Dispose();

		private void OnLicenses(object sender, RoutedEventArgs e) => OpenFolder(LicenseFolder);
	}
}

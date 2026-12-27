using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Asks for the kind, the name and the place of a new view and creates it.</summary>
	public partial class NewViewDialog : Window
	{
		private readonly DesignerModel model;
		private readonly ViewItem near;
		private ProjectClasses project;
		private bool filling, creating;
		/// <summary>The namespace that follows from the folder. If the field has another one, it was typed by the user.</summary>
		private string usualSpace = "";

		/// <summary>The project and the folder are first those of the given view. Without a view the project can be given itself.</summary>
		public NewViewDialog(DesignerModel model, ViewItem near, string steticFile = null)
		{
			this.model = model;
			this.near = near;
			filling = true;
			InitializeComponent();
			filling = false;
			ProjectBox.ItemsSource = model.SteticProjects;
			ProjectBox.Visibility = ProjectCaption.Visibility = model.SteticProjects.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
			ProjectBox.SelectedIndex = Math.Max(0, model.SteticProjects.ToList().FindIndex(p => p.Value == (near?.Project.SteticFile ?? steticFile)));
		}

		private string SteticFile => ((KeyValuePair<string, string>)ProjectBox.SelectedItem).Value;

		private void OnLoaded(object sender, RoutedEventArgs e) => NameBox.Focus();

		private void OnProject(object sender, SelectionChangedEventArgs e)
		{
			project = null;
			try {
				project = new ProjectClasses(SteticFile);
			} catch(Exception ex) when(IsExpected(ex)) {
				Message.Text = ex.Message;
				CreateButton.IsEnabled = false;
				return;
			}
			filling = true;
			FolderBox.ItemsSource = project.Folders;
			FolderBox.Text = near != null && near.Project.SteticFile == SteticFile ? project.FolderOf(near.Id) ?? "" : "";
			SpaceBox.Text = usualSpace = project.NamespaceOf(FolderBox.Text);
			filling = false;
			Check();
		}

		private void OnKind(object sender, SelectionChangedEventArgs e) => Check();

		private void OnChanged(object sender, TextChangedEventArgs e)
		{
			if(filling || project == null)
				return;
			if(e.OriginalSource != NameBox && e.OriginalSource != SpaceBox) {
				bool follows = SpaceBox.Text == usualSpace;
				usualSpace = project.NamespaceOf(FolderBox.Text.Trim());
				filling = true;
				if(follows)
					SpaceBox.Text = usualSpace;
				filling = false;
			}
			Check();
		}

		private NewView View => new NewView(project, (ViewKind)KindBox.SelectedIndex, NameBox.Text, FolderBox.Text, SpaceBox.Text);

		private void Check()
		{
			if(filling || creating || project == null)
				return;
			var view = View;
			string problem = view.FindProblem(model.DocumentOf(SteticFile));
			CreateButton.IsEnabled = problem == null;
			// An empty name is not a mistake yet
			Message.Text = view.Name.Length == 0 ? "" : problem;
			FilesText.Text = view.Name.Length == 0 ? "" : view.ClassInclude + "\n" + view.CodeInclude + "\nand the lines about them in gui.stetic and " + Path.GetFileName(project.ProjectFile);
		}

		private async void OnCreate(object sender, RoutedEventArgs e) => await CreateAsync();

		public async Task<bool> CreateAsync()
		{
			creating = true;
			Fields.IsEnabled = CreateButton.IsEnabled = false;
			Message.Text = "";
			string problem;
			try {
				await model.CreateViewAsync(SteticFile, View);
				problem = null;
			} catch(Exception ex) when(IsExpected(ex)) {
				problem = "Not created: " + ex.Message;
			} finally {
				creating = false;
				Fields.IsEnabled = true;
			}
			if(problem == null) {
				Close();
				return true;
			}
			Check();
			Message.Text = problem;
			return false;
		}

		/// <summary>The files are being written.</summary>
		private void OnClosing(object sender, CancelEventArgs e) => e.Cancel = creating;

		private static bool IsExpected(Exception ex) => ex is EditException || ex is GenerationException || ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidDataException || ex is BadImageFormatException || ex is ArgumentException || ex is NotSupportedException;
	}
}

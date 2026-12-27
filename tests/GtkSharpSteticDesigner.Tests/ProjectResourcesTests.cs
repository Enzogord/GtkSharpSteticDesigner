using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>Pictures embedded into a project: reading them from csproj and adding new ones.</summary>
	public class ProjectResourcesTests
	{
		/// <summary>A red 2x2 picture.</summary>
		public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAE0lEQVR4nGP4z8DwnwGM/zMwAAAf7gP9NRsAMwAAAABJRU5ErkJggg==");

		private TempProject project, outside;
		private string projectFile;

		[SetUp]
		public void SetUp()
		{
			project = new TempProject();
			outside = new TempProject();
			projectFile = Path.Combine(project.Root, "My.csproj");
			File.WriteAllText(project.File("gui.stetic"), "<stetic-interface />");
		}

		[TearDown]
		public void TearDown()
		{
			project.Dispose();
			outside.Dispose();
		}

		private string Picture(TempProject where, string name, byte[] content = null)
		{
			string file = Path.Combine(where.Root, name);
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllBytes(file, content ?? Png);
			return file;
		}

		private ProjectResources Load(string items, string newLine = "\n", bool bom = false)
		{
			string text = ("<Project>\n  <PropertyGroup>\n    <RootNamespace>My.App</RootNamespace>\n  </PropertyGroup>\n" + items + "</Project>\n").Replace("\n", newLine);
			File.WriteAllText(projectFile, text, new UTF8Encoding(bom));
			return ProjectResources.Load(project.File("gui.stetic"));
		}

		[TestCase("icons\\add.png", "My.App.icons.add.png")]
		[TestCase("add.png", "My.App.add.png")]
		[TestCase("my icons\\2x\\a-b (1).png", "My.App.my_icons._2x.a-b (1).png")]
		[TestCase("a.b\\c.png", "My.App.a.b.c.png")]
		public void ResourceIsNamedLikeMSBuildDoes(string file, string name)
		{
			Picture(project, file);
			var image = Load("<ItemGroup><EmbeddedResource Include=\"" + file.Replace("(", "%28").Replace(")", "%29") + "\" /></ItemGroup>").Images.Single();
			Assert.That(image.Name, Is.EqualTo(name));
			Assert.That(image.Value, Is.EqualTo("resource:" + name));
		}

		[Test]
		public void ExplicitNamesAreReadAndOtherFilesAreSkipped()
		{
			Picture(project, "a.png");
			Picture(project, "b.png");
			var resources = Load("<ItemGroup><EmbeddedResource Include=\"a.png\"><LogicalName>short.png</LogicalName></EmbeddedResource><EmbeddedResource Include=\"b.png\" LogicalName=\"attribute.png\" />"
				+ "<EmbeddedResource Include=\"missing.png\" /><EmbeddedResource Include=\"gtk-gui\\gui.stetic\" /><EmbeddedResource Include=\"all\\**\\*.png\" /></ItemGroup>");
			Assert.That(resources.Images.Select(i => i.Name), Is.EqualTo(new[] { "attribute.png", "short.png" }));
		}

		[TestCase("\n", false)]
		[TestCase("\r\n", true)]
		public void AddedPictureChangesOneLineOfProject(string newLine, bool bom)
		{
			Picture(project, "icons\\old.png");
			var resources = Load("  <ItemGroup>\n    <!-- <EmbeddedResource Include=\"icons\\zzz.png\" /> -->\n    <EmbeddedResource Include=\"icons\\old.png\" />\n    <EmbeddedResource Include=\"other.xml\">\n      <LogicalName>x</LogicalName>\n    </EmbeddedResource>\n  </ItemGroup>\n", newLine, bom);
			var before = Encoding.UTF8.GetString(File.ReadAllBytes(projectFile));
			var added = resources.Add(Picture(outside, "new (1).png"), "icons");
			Assert.That(added.Name, Is.EqualTo("My.App.icons.new (1).png"));
			Assert.That(File.ReadAllBytes(Path.Combine(project.Root, "icons", "new (1).png")), Is.EqualTo(Png));
			string old = "    <EmbeddedResource Include=\"icons\\old.png\" />" + newLine;
			Assert.That(Encoding.UTF8.GetString(File.ReadAllBytes(projectFile)), Is.EqualTo(before.Replace(old, old + "    <EmbeddedResource Include=\"icons\\new %281%29.png\" />" + newLine)));
			Assert.That(ProjectResources.Load(project.File("gui.stetic")).Images.Select(i => i.Name), Is.EqualTo(new[] { added.Name, "My.App.icons.old.png" }));
		}

		[Test]
		public void FirstPictureCreatesItemGroup()
		{
			var added = Load("").Add(Picture(outside, "first.png"), "icons\\new");
			Assert.That(ProjectResources.Load(project.File("gui.stetic")).Images.Single().Name, Is.EqualTo(added.Name).And.EqualTo("My.App.icons.new.first.png"));
		}

		[Test]
		public void PictureOfProjectIsNotCopiedOrAddedTwice()
		{
			string file = Picture(project, "pictures\\own.png");
			var resources = Load("");
			resources.Add(file, "icons");
			Assert.That(Directory.Exists(Path.Combine(project.Root, "icons")), Is.False);
			string text = File.ReadAllText(projectFile);
			resources = ProjectResources.Load(project.File("gui.stetic"));
			Assert.That(resources.Add(file, "icons").Name, Is.EqualTo("My.App.pictures.own.png"));
			Assert.That(resources.Add(Picture(outside, "own.png"), "pictures").Name, Is.EqualTo("My.App.pictures.own.png"), "the same picture from another place");
			Assert.That(File.ReadAllText(projectFile), Is.EqualTo(text));
		}

		[Test]
		public void BadPictureLeavesProjectAlone()
		{
			Picture(project, "icons\\a.png");
			var resources = Load("");
			string text = File.ReadAllText(projectFile);
			void Fails(string file, string folder, string message) => Assert.That(Assert.Throws<EditException>(() => resources.Add(file, folder)).Message, Does.Contain(message));
			Fails(Picture(outside, "a.png", Png.Concat(new byte[1]).ToArray()), "icons", "another picture");
			Fails(Picture(outside, "a.txt"), "icons", "Supported");
			Fails(Picture(outside, "flag.ru.png"), "icons", "language");
			Fails(Picture(outside, "b.png"), "..\\elsewhere", "inside the project");
			Assert.That(File.ReadAllText(projectFile), Is.EqualTo(text));
			Assert.That(Directory.GetFiles(Path.Combine(project.Root, "icons")).Length, Is.EqualTo(1));
		}

		[Test]
		public void ThereMayBeNoProject() => Assert.That(ProjectResources.Load(project.File("gui.stetic")), Is.Null);
	}
}

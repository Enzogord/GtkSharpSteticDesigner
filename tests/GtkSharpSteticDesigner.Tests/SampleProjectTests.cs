using System.Linq;
using NUnit.Framework;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The code of a whole project must not change by accident.</summary>
	public class SampleProjectTests
	{
		private readonly Fixture fixture = Fixture.Sample;

		[Test]
		public void CodeOfEveryViewIsTheSame()
		{
			var catalog = fixture.NewCatalog();
			var views = fixture.NewDocument().Views;
			Assert.That(views.Count, Is.EqualTo(6));
			foreach(var view in views)
				Assert.That(ViewCodeGenerator.Generate(view.Element, catalog).Code, Is.EqualTo(fixture.Text(view.Id + ".cs")), view.Id);
		}

		[Test]
		public void SharedCodeIsTheSame() => Assert.That(SharedCodeGenerator.Generate(fixture.NewDocument()), Is.EqualTo(fixture.Text("generated.cs")));

		/// <summary>Controls with a short prefix are containers as the standard ones are, and composite controls are not.</summary>
		[Test]
		public void PrefixedContainersHavePlaces()
		{
			var document = fixture.NewDocument();
			var catalog = fixture.NewCatalog();
			var editor = new ViewEditor(document, document.FindView("Sample.Views.DetailsView"), catalog, new Conventions(document, catalog));
			Assert.That(EmptySlot.Of(editor.Find("xtable1")).Select(s => s.Id), Is.EqualTo(new[] { "xtable1/1,0", "xtable1/1,1" }));
			Assert.That(EmptySlot.Of(editor.Find("xvboxMain")).Count, Is.EqualTo(1));
			Assert.That(editor.Accepts(editor.Find("xvboxMain")));
			string picker = editor.Add("Sample.Widgets.DatePicker", "xvboxMain", Place.Inside);
			Assert.That(EmptySlot.Of(editor.Find(picker)), Is.Empty);
			Assert.That(editor.Accepts(editor.Find(picker)), Is.False);
		}
	}
}

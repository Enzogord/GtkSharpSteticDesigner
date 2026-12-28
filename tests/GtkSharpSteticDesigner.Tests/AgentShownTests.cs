using System.Threading.Tasks;
using NUnit.Framework;

namespace GtkSharpSteticDesigner.Tests
{
	public partial class SolutionTests
	{
		/// <summary>The window asks for a new picture while the code of an edit is still being generated.</summary>
		[Test]
		public async Task CodeOfAnAgentEditIsShownWhenThePictureIsDrawnAgain()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Third");
			await EditByAgent("App.Third", "First", Op("set", "element", "label1", "name", "LabelProp", "value", "One"));

			var edit = EditByAgent("App.Third", "Second", Op("set", "element", "label1", "name", "LabelProp", "value", "Two"));
			await model.SetShowHiddenAsync(true);
			await edit;

			Assert.That(model.MarkupText, Does.Contain(">Two<"));
			Assert.That(model.CodeText, Does.Contain("\"Two\""));
		}
	}
}

using System.Reflection;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>The version of the designer as people read it: "0.1-beta" is "0.1 Beta".</summary>
	internal sealed class ProductVersion
	{
		public static readonly ProductVersion Current = new ProductVersion(typeof(ProductVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion);

		public ProductVersion(string version)
		{
			IsBeta = version.Contains("-beta");
			Text = IsBeta ? version.Replace("-beta.", " Beta ").Replace("-beta", " Beta") : version;
		}

		public string Text { get; }
		public bool IsBeta { get; }
		/// <summary>The name of the designer in the title of its window.</summary>
		public string Title => "GtkSharpSteticDesigner" + (IsBeta ? " Beta" : "");
	}
}

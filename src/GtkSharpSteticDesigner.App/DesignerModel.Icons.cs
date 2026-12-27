using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Icons registered by the project that is shown.</summary>
	public sealed partial class DesignerModel
	{
		public IReadOnlyList<ProjectIcon> ProjectIconList => project == null ? new ProjectIcon[0] : ProjectIcons.List(document);

		/// <summary>Writes a change of the icons into gui.stetic and generated.cs. Unsaved changes of views stay unsaved.</summary>
		public Task ChangeIconsAsync(ChangeSet changes) => ChangeIconsAsync(project, changes);

		private async Task ChangeIconsAsync(OpenedProject opened, ChangeSet changes)
		{
			await writing.WaitAsync();
			try {
				var written = Task.Run(() => changes.Write());
				creation = written;
				await written;
			} finally {
				writing.Release();
			}
			await ReloadAsync(opened);
			UpdateDetails();
			await RefreshMarksAsync();
		}

		/// <summary>What keeps the icon from being renamed or deleted, with the unsaved changes.</summary>
		public IReadOnlyList<string> IconUsers(string name) => project == null ? new string[0] : ProjectIcons.Users(document, name);
	}
}

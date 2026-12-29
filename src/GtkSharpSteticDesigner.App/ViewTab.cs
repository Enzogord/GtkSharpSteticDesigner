using System;
using System.Collections.Generic;
using System.ComponentModel;
using GtkSharpSteticDesigner.Core;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>An open view. The tab remembers what was selected in it while another one is on the screen.</summary>
	public sealed class ViewTab : INotifyPropertyChanged
	{
		private bool isCurrent, isModified, isNew;

		internal ViewTab(OpenedProject project, string id)
		{
			Project = project;
			Id = id;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		internal OpenedProject Project { get; }
		public string Id { get; private set; }
		public string Name => Id.Substring(Id.LastIndexOf('.') + 1);
		public string Description => Id + "\n" + Project.Name + (IsModified ? "\nNot saved" : "") + (IsNew ? "\nChanged by an agent since you looked at it" : "");

		/// <summary>The tab on the screen.</summary>
		public bool IsCurrent { get => isCurrent; internal set => Set(ref isCurrent, value); }
		public bool IsModified { get => isModified; internal set => Set(ref isModified, value); }
		/// <summary>An agent has changed the view, and the user has not looked at it since then.</summary>
		public bool IsNew { get => isNew; internal set => Set(ref isNew, value); }

		internal string SelectedId;
		internal ISet<string> Collapsed = new HashSet<string>();
		/// <summary>The last picture and what it was drawn from.</summary>
		internal RenderResult Picture;
		internal string PictureSource;

		internal bool Shows(OpenedProject project, string view) => Project == project && Id == view;

		internal void Rename(string id)
		{
			if(SelectedId == Id)
				SelectedId = id;
			Id = id;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}

		private void Set(ref bool field, bool value)
		{
			if(field == value)
				return;
			field = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}
	}
}

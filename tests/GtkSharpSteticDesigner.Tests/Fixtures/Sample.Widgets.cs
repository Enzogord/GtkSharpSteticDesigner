using System;
using System.ComponentModel;

[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

// The controls of the sample project: the standard ones with a property of their own, as many libraries have
namespace Sample.Widgets
{
	[ToolboxItem(true), Category("Sample")]
	public class xButton : Gtk.Button { public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xCheckButton : Gtk.CheckButton { public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xEntry : Gtk.Entry { public string Key { get; set; } public event EventHandler Accepted { add { } remove { } } }

	[ToolboxItem(true), Category("Sample")]
	public class xHBox : Gtk.HBox { public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xLabel : Gtk.Label { public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xSpinButton : Gtk.SpinButton { public xSpinButton() : base(0, 100, 1) { } public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xTable : Gtk.Table { public xTable() : base(1, 1, false) { } public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xTreeView : Gtk.TreeView { public string Key { get; set; } }

	[ToolboxItem(true), Category("Sample")]
	public class xVBox : Gtk.VBox { public string Key { get; set; } }

	/// <summary>A composite control: its contents are its own business.</summary>
	[ToolboxItem(true), Category("Sample")]
	public class DatePicker : Gtk.HBox { public DateTime Date { get; set; } public bool WithTime { get; set; } }
}

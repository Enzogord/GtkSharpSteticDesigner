using System.Windows.Input;

namespace GtkSharpSteticDesigner.App
{
	/// <summary>Pressed keys written as Gtk.Accelerator.Name writes them, which is how they are kept in the markup.</summary>
	public static class Accelerator
	{
		/// <summary>Null for a modifier alone and for keys that GTK# projects cannot use as shortcuts.</summary>
		public static string Name(Key key, ModifierKeys modifiers)
		{
			string name = KeyName(key);
			// The GTK of GTK# 2.12.45 calls Control "Primary" and names it first
			return name == null ? null : ((modifiers & ModifierKeys.Control) != 0 ? "<Primary>" : "") + ((modifiers & ModifierKeys.Shift) != 0 ? "<Shift>" : "")
				+ ((modifiers & ModifierKeys.Alt) != 0 ? "<Alt>" : "") + name;
		}

		private static string KeyName(Key key)
		{
			if(key >= Key.A && key <= Key.Z)
				return key.ToString().ToLowerInvariant();
			if(key >= Key.D0 && key <= Key.D9)
				return ((int)(key - Key.D0)).ToString();
			if(key >= Key.NumPad0 && key <= Key.NumPad9)
				return "KP_" + (int)(key - Key.NumPad0);
			if(key >= Key.F1 && key <= Key.F24)
				return key.ToString();
			switch(key) {
				case Key.Return: return "Return";
				case Key.Escape: return "Escape";
				case Key.Tab: return "Tab";
				case Key.Space: return "space";
				case Key.Back: return "BackSpace";
				case Key.Delete: return "Delete";
				case Key.Insert: return "Insert";
				case Key.Home: return "Home";
				case Key.End: return "End";
				case Key.PageUp: return "Page_Up";
				case Key.PageDown: return "Page_Down";
				case Key.Left: return "Left";
				case Key.Right: return "Right";
				case Key.Up: return "Up";
				case Key.Down: return "Down";
				case Key.Add: return "KP_Add";
				case Key.Subtract: return "KP_Subtract";
				case Key.Multiply: return "KP_Multiply";
				case Key.Divide: return "KP_Divide";
				case Key.OemPlus: return "equal";
				case Key.OemMinus: return "minus";
				case Key.OemComma: return "comma";
				case Key.OemPeriod: return "period";
				default: return null;
			}
		}
	}
}

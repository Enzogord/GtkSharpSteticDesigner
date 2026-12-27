using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>
	/// An empty slot of a container. Its name consists of the container name and an index or a cell: "hbox1/2", "table1/0,3".
	/// A slash never occurs in element names.
	/// </summary>
	public sealed class EmptySlot
	{
		private static readonly HashSet<string> single = new HashSet<string> { "Bin", "Window", "Frame", "AspectFrame", "Alignment", "ScrolledWindow", "Viewport", "Expander", "EventBox" };
		private static readonly HashSet<string> lines = new HashSet<string> { "HBox", "VBox", "HButtonBox", "VButtonBox", "Notebook" };

		public string Id { get; private set; }
		/// <summary>The index among the children. Not used for tables.</summary>
		public int Index { get; private set; } = -1;
		public int Row { get; private set; } = -1;
		public int Column { get; private set; } = -1;
		/// <summary>The child node with a placeholder. Null if the container is simply empty. In a table the node is not tied to a cell.</summary>
		public XmlElement Child { get; private set; }
		public bool IsCell => Row >= 0;
		/// <summary>The place for the first button of a toolbar.</summary>
		public bool IsButton { get; private set; }

		public static bool IsSlot(string id) => id != null && id.Contains("/");
		public static string ContainerOf(string id) => id.Substring(0, id.IndexOf('/'));

		/// <summary>The contents of a container without labels and internal parts.</summary>
		public static List<XmlElement> Children(XmlElement container) =>
			container.Elements("child").Where(c => !c.HasAttribute("internal-child") && c["packing"]?.Value("type") == null).ToList();

		public static IReadOnlyList<EmptySlot> Of(XmlElement container)
		{
			string kind = Kind(container);
			if(kind == "Table")
				return Cells(container);
			var children = Children(container);
			var result = new List<EmptySlot>();
			if(BarItem.IsBar(container) && !BarItem.Of(container).Any())
				result.Add(new EmptySlot { Id = container.Id() + "/0", Index = 0, IsButton = true });
			for(int i = 0; i < children.Count; i++)
				if(children[i]["widget"] == null)
					result.Add(new EmptySlot { Id = container.Id() + "/" + i, Index = i, Child = children[i] });
			int least = kind == "HPaned" || kind == "VPaned" ? 2 : single.Contains(kind) || lines.Contains(kind) ? 1 : 0;
			for(int i = children.Count; i < least; i++)
				result.Add(new EmptySlot { Id = container.Id() + "/" + i, Index = i });
			return result;
		}

		/// <summary>
		/// Libraries often have their own versions of the standard controls with a short prefix, such as xButton or xHBox. They work as the originals do.
		/// Returns the name without the prefix, or an empty string for other classes.
		/// </summary>
		internal static string WrappedName(string type)
		{
			string name = type.Substring(type.LastIndexOf('.') + 1);
			int prefix = name.TakeWhile(char.IsLower).Count();
			return prefix > 0 && prefix <= 3 ? name.Substring(prefix) : "";
		}

		/// <summary>Ready-made composite controls also derive from boxes, but they are not empty containers.</summary>
		private static string Kind(XmlElement widget)
		{
			string type = widget.Class();
			if(HasOwnContents(widget))
				return "Bin";
			if(type.StartsWith("Gtk."))
				return type.Substring(4);
			string kind = WrappedName(type);
			if(IsKnown(kind) || !Children(widget).Any())
				return kind;
			// A container of another library is seen by its contents
			return widget.Property("NRows") != null || widget.Property("NColumns") != null ? "Table" : "Contents";
		}

		/// <summary>A button with contents of its own instead of a text. In the controls of libraries Stetic shows no place for them.</summary>
		private static bool HasOwnContents(XmlElement widget)
		{
			string type = widget.Class();
			return (type == "Gtk.Button" || type == "Gtk.ToggleButton") && widget.Value("Type") == "Custom" || (type == "Gtk.CheckButton" || type == "Gtk.RadioButton") && widget.Value("HasLabel") == "False";
		}

		private static bool IsKnown(string kind) => kind == "Table" || kind == "HPaned" || kind == "VPaned" || kind == "Fixed" || single.Contains(kind) || lines.Contains(kind);

		/// <summary>A container that shows its contents in the markup, unlike a composite control.</summary>
		internal static bool IsContainer(XmlElement widget)
		{
			string kind = Kind(widget);
			return kind == "Contents" || IsKnown(kind);
		}

		internal static bool IsTable(XmlElement container) => Kind(container) == "Table";

		/// <summary>A button that can take one element instead of its text.</summary>
		internal static bool IsOpenButton(XmlElement widget) => HasOwnContents(widget);

		private static int Number(XmlElement owner, string name, int other) =>
			int.TryParse(owner?.Value(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : other;

		private static List<EmptySlot> Cells(XmlElement table)
		{
			int rows = Math.Min(200, Number(table, "NRows", 1)), columns = Math.Min(200, Number(table, "NColumns", 1));
			var used = Children(table).Where(c => c["widget"] != null).Select(c => c["packing"])
				.Select(p => new[] { Number(p, "TopAttach", 0), Number(p, "BottomAttach", 1), Number(p, "LeftAttach", 0), Number(p, "RightAttach", 1) }).ToList();
			var result = new List<EmptySlot>();
			for(int row = 0; row < rows; row++)
				for(int column = 0; column < columns; column++)
					if(used.All(c => row < c[0] || row >= c[1] || column < c[2] || column >= c[3]))
						result.Add(new EmptySlot { Id = table.Id() + "/" + row + "," + column, Row = row, Column = column });
			return result;
		}
	}
}

using System.Collections.Generic;
using System.Linq;

namespace GtkSharpSteticDesigner.Mcp
{
	/// <summary>A tool as the agent sees it. The window runs it, except list_windows.</summary>
	public sealed class Tool
	{
		public string Name, Title, Description;
		public bool IsReading;
		public Dictionary<string, object> Properties = new Dictionary<string, object>();
		public string[] Required = new string[0];

		public IEnumerable<string> Arguments => Properties.Keys;

		public Dictionary<string, object> Describe()
		{
			var schema = new Dictionary<string, object> { ["type"] = "object", ["properties"] = Properties, ["additionalProperties"] = false };
			if(Required.Length > 0)
				schema["required"] = Required;
			return new Dictionary<string, object> {
				["name"] = Name, ["title"] = Title, ["description"] = Description, ["inputSchema"] = schema,
				["annotations"] = new Dictionary<string, object> { ["readOnlyHint"] = IsReading, ["destructiveHint"] = Name == "save", ["openWorldHint"] = false }
			};
		}
	}

	public static class ToolList
	{
		private const string ViewText = "Name of the view, e.g. Sample.Dialogs.OrderDialog. The last part is enough if it is unique";

		private static Dictionary<string, object> Of(string type, string description, params string[] options)
		{
			var result = new Dictionary<string, object> { ["type"] = type, ["description"] = description };
			if(options.Length > 0)
				result["enum"] = options;
			return result;
		}

		/// <summary>The required arguments are marked with an asterisk.</summary>
		private static Tool New(string name, string title, bool isReading, string description, params object[] arguments)
		{
			var tool = new Tool { Name = name, Title = title, IsReading = isReading, Description = description };
			var required = new List<string>();
			for(int i = 0; i < arguments.Length; i += 2) {
				string key = ((string)arguments[i]).TrimEnd('*');
				tool.Properties[key] = arguments[i + 1];
				if(((string)arguments[i]).EndsWith("*"))
					required.Add(key);
			}
			if(name != "list_windows")
				tool.Properties["window"] = Of("string", "Id of the designer window from list_windows. Needed only if several windows are open");
			tool.Required = required.ToArray();
			return tool;
		}

		private static readonly Dictionary<string, object> operations = new Dictionary<string, object> {
			["type"] = "array", ["minItems"] = 1, ["description"] = "Operations in the order they are made. Later ones can use the elements created by the earlier ones",
			["items"] = new Dictionary<string, object> {
				["type"] = "object", ["required"] = new[] { "op" }, ["additionalProperties"] = false,
				["properties"] = new Dictionary<string, object> {
					["op"] = Of("string", "What to do", "add", "add_toolbar_button", "add_toolbar_separator", "add_empty_slot", "delete", "move", "move_by", "move_to_cell", "rename", "set", "reset",
						"set_packing", "reset_packing", "set_handler", "resize", "insert_row", "insert_column", "delete_row", "delete_column", "delete_page", "insert_button", "set_translated", "add_menu_item", "add_menu_separator", "set_action_group"),
					["element"] = Of("string", "Name of the element to change, from get_structure"),
					["target"] = Of("string", "For add and move: a container, an empty slot such as vbox1/2 or table1/0,3, or a neighbour. For rows and columns: the table. For toolbar buttons: the toolbar or its item such as toolbar1#0. For insert_button: the button box, for example of a dialog, element is the button next to it"),
					["place"] = Of("string", "Where to put it relative to the target", "auto", "inside", "before", "after"),
					["type"] = Of("string", "Class of the new control, e.g. Gtk.Entry. See list_controls"),
					["name"] = Of("string", "Name of the property, of the packing property or of the event, from get_properties"),
					["value"] = Of("string", "New value as in get_properties: True, False, a number, a text. For set_handler the method name, empty to remove it. For set_translated True or False: whether the written text is translated. Several flags are separated by commas. For add_menu_item the name of an existing action, without it a new one is created; place inside adds to the submenu of the target item. For set_action_group the name of a group of the view"),
					["new_name"] = Of("string", "For rename, add and add_toolbar_button: the name of the element, or of the action of a button"),
					["delta"] = Of("integer", "For move_by: how many places, negative to move back"),
					["row"] = Of("integer", "For move_to_cell, from 0"), ["column"] = Of("integer", "For move_to_cell, from 0"),
					["index"] = Of("integer", "For rows, columns and pages of a notebook (delete_page, target is the notebook), from 0"),
					["width"] = Of("integer", "For resize: the design size of the view"), ["height"] = Of("integer", "For resize")
				}
			}
		};

		public static readonly IReadOnlyList<Tool> All = new[] {
			New("list_windows", "Open designer windows", true, "Lists the open windows of GtkSharpSteticDesigner with the solutions opened in them."),
			New("get_status", "State of the designer", true, "What is open in the designer, what the user looks at, which views have unsaved changes, and whether you may save and create views."),
			New("list_views", "Find views", true, "Lists the views of the opened projects.", "search", Of("string", "Parts of the name separated by spaces, all of them must match"), "unsaved", Of("boolean", "Only views with unsaved changes")),
			New("get_structure", "Structure of a view", true, "The tree of the elements of a view: name, class, text. Empty slots (vbox1/2), toolbar items (toolbar1#0) are shown too and can be used as targets in edit_view.", "view*", Of("string", ViewText)),
			New("get_properties", "Properties of an element", true, "Properties, packing and events of an element with their values and possible choices.", "view*", Of("string", ViewText), "element", Of("string", "Name of the element, by default the view itself"), "all", Of("boolean", "Also the rarely used ones")),
			New("get_picture", "Picture of a view", true, "Draws a view with its unsaved changes, as GTK shows it.", "view*", Of("string", ViewText), "element", Of("string", "Open the notebook page with this element and tell where it is"), "hidden", Of("boolean", "Show elements with Visible = False"), "empty_slots", Of("boolean", "Show the empty slots")),
			New("get_markup", "Stetic markup", true, "The XML of a view or of its element with the unsaved changes.", "view*", Of("string", ViewText), "element", Of("string", "Name of the element, by default the whole view"), "changes", Of("boolean", "Only what differs from the saved markup")),
			New("get_code", "Generated C# code", true, "The code generated from the current markup of a view.", "view*", Of("string", ViewText), "changes", Of("boolean", "Only what saving will change in the code file")),
			New("list_controls", "Available controls", true, "Classes that can be added to a view, the most used in the project first.", "view*", Of("string", ViewText), "search", Of("string", "Part of the class name")),
			New("show_view", "Show to the user", false, "Opens a view in the window of the user and selects an element. Reading and editing do not need it, use it only when the user should look there.", "view*", Of("string", ViewText), "element", Of("string", "Name of the element to select")),
			New("edit_view", "Edit a view", false, "Changes a view: all operations are made or none. The edits appear in the designer at once and stay unsaved. Calls with the same task make one step of undo for the user.",
				"view*", Of("string", ViewText), "task*", Of("string", "Short title of the request of the user. Repeat it exactly in all calls that belong to the same request"), "operations*", operations),
			New("create_view", "Create a view", false, "Creates an empty widget, dialog or window with its class and writes it to disk at once, which undo_task cannot take back. Works only if the user has allowed it in the designer. Call it only when the user asks for a new view. Fill it with edit_view then.",
				"name*", Of("string", "Name of the class without the namespace"), "kind*", Of("string", "What to create", "widget", "dialog", "window"), "project", Of("string", "Name of the project from get_status. Needed if several projects are opened"),
				"folder", Of("string", "Folder of the class relative to the project, by default the project folder. A new one is created"), "namespace", Of("string", "By default it follows from the folder")),
			New("undo_task", "Undo the last task", false, "Takes back your last task in a view, if the user has not changed the view after it.", "view*", Of("string", ViewText)),
			New("save", "Save", false, "Writes gui.stetic and the generated code of the views you have changed. If you have renamed elements or event handlers, their names in the code written by hand are changed too, and the answer lists these files. Works only if the user has allowed it in the designer. Call it only when the user asks to save.")
		};
	}
}

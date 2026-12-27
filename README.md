# GtkSharpSteticDesigner

A designer of Stetic views for GTK# 2.12.45.

Reads `gui.stetic` and generates the code of dialogs without MonoDevelop. The generator, the command line tool and the editing window are ready. Deleting views, moving them to another namespace and editing menus are not supported yet.

Everything in this repository is written in English: interface, messages, comments, tests, documentation and commit messages. The only exceptions are the real Sample data in `Fixtures` and its lines quoted in `*.known.txt`, and the examples of non-Latin text in `tests/GtkSharpSteticDesigner.ReferenceTests`.

## Command line

```
dotnet build
stetic check <project> [view]
stetic check <solution.sln>
stetic generate <project> <view>
```

The program is `src/GtkSharpSteticDesigner.Cli/bin/Debug/net48/stetic.exe`. `check` only reads. `generate` changes a single file. `gui.stetic` is the only source of truth: manual edits in a code file are replaced without a question. The project must be built first, because the properties and events of the controls are taken from the libraries.

## Window

`src/GtkSharpSteticDesigner.App/bin/Debug/net48/GtkSharpSteticDesigner.exe [solution or project] [view file]`

Without arguments the window shows the projects and solutions opened before, the last one first. A click opens one, "✕" removes it from the list. The panels appear when something is opened. The list is kept in `%APPDATA%\GtkSharpSteticDesigner\settings.xml`, the place for all settings of the user (those of the former `%APPDATA%\SteticDesigner` are taken over at the first start). The states of "Show hidden elements", "Show empty slots", "Show all properties and events" and "Show namespaces" (under the list of views) are kept there too. The window is maximized at the first start, and after that it opens as it was closed: maximized, or with the same size and place.

Only a solution or a project (csproj or its folder) can be opened, `gui.stetic` itself cannot. If an IDE passes the code file of a view, its project is opened with that view at once. A click on the picture or on a tree row selects an element and switches to its tab. 

Every two seconds the designer checks the opened files on disk:
- If another program has changed `gui.stetic`, the solution or its projects, a bar at the bottom offers to reload them. Unsaved changes are kept; conflicts are shown separately. "Not now" hides the bar until the next change
- Rebuilt libraries are picked up without asking. If that changes the generated code of some views, they are listed with the reason, for example a property that no longer exists. "Update the code" writes the new code of these views, "Dismiss" leaves the files as they are. Only changes made while the designer is open are found; `stetic check` compares everything
- "Reload project" in the File menu (F5) re-reads everything at once

A solution opens all its projects that have `gui.stetic`:
- Views are listed by project, and the search covers all of them. The header of a project shows its unsaved views and the git submodule it is in
- Icons before a view show the state of its code file in git: modified, added (also untracked), deleted, staged. "≠" marks a view whose code file does not match the saved markup, and the number of such views in all projects is on its filter button. Marked views are bold, and the tooltip gives the details. Git is only read, and submodules are included
- The buttons above the search box show only the views with that mark, and their tooltips name the marks. The first one, a dot, shows the views with unsaved changes. Several pressed buttons add up: a view with any of these marks is shown. The search works together with them: a view must match both
- The button with two arrows next to them shows the open view in the list, like "Sync with Active Document" in Visual Studio. It expands the project and clears the search and the filter if they hide the view
- The right button selects a view or the header of a project, and the context menu works with it. The view is not opened by this. For a project "New view..." creates the view in it and "Update the code" takes all its outdated views in the list
- "New view..." in the File menu (Ctrl+N) and in the context menu of the views list creates a widget, a dialog or a window from the templates of MonoDevelop. It writes the class, its generated half, the lines in the csproj and in `gui.stetic` at once, so Undo does not take it back. Existing files are never replaced, and if something fails, the project is left as it was. Unsaved edits of other views stay unsaved
- "Rename..." in the context menu of the views list (F2) gives a view another name everywhere, see Renaming
- "Open the code file location" in the context menu of the views list shows the generated file of the view in Explorer
- To bring outdated code in line with the markup, press "Update the code" on the Code tab, or select views in the list (Ctrl and Shift work, the context menu can select all outdated ones) and choose "Update the code" there. Only the code files are written. If event handlers or elements would disappear from the code because the markup does not have them, a list of them is shown first, and such views are not selected. The same question is asked on saving
- The Stetic and Code tabs highlight the syntax with AvalonEdit (MIT, the license is in `licenses`)
- Line numbers on the Stetic tab are those of `gui.stetic` on disk, on the Code tab those of the code file. A removed line has its old number. Edits of other views that are not saved yet are not counted
- Before the first edit of a view whose code differs from the markup the designer shows the differences and asks, because saving replaces that code. "Cancel" leaves the view as it was. After "Change the view" the question is not repeated for this view, not even on saving, unless its code file changes
- F12, or a double click on a control in the picture or in the tree, opens the view of that control, also from another project. Alt+Left returns
- Libraries are found through the project references, and the last build of each one is used, so outdated paths in `gui.stetic` do not matter. The file itself is not changed
- A library view that differs from the built library is drawn from its current markup, so an edit is visible at once wherever the control is used. What the control adds in its own code is not visible until the library is built
- Ctrl+S saves all changed projects, dependencies first. Nothing is written if one of them has a conflict or an error. Submodules have to be committed separately
- A new property or a new control class is known only after the library is built

Editing:
- The tabs on the right are Properties, Controls and Structure (the tree of elements); the views are always listed on the left
- Buttons of a `Gtk.Toolbar` are references to actions, as in MonoDevelop. "Add button" and "Add separator" are in the context menu of the toolbar and of its items, and a double click on "New button" of an empty toolbar adds the first one. Items are shown in the tree, selected on the picture, moved by dragging or with Alt+Up and Alt+Down, and deleted with Del; the action goes with its last button. The name of a new action follows its text or icon until the view is saved. Actions shared by the whole project are only shown. A control dropped on a toolbar is refused, except at its edges, where it goes next to the toolbar
- Drag a control from the Controls tab onto the picture, or over the header of the Structure tab and onto the tree, or double-click it to add it to the selected element
- Elements are moved with the mouse, Alt+Up and Alt+Down change the order, table rows and columns are added from the context menu
- The view is resized by dragging the handles at its right and bottom edges, or with "Design width" and "Design height" of its root element. A view cannot be smaller than its contents. For a window or dialog this is also its initial size in the program; for a widget it only affects the designer, and `WidthRequest` and `HeightRequest` set its minimum size in the program
- A picture property, such as `Icon` of a button or `Pixbuf` of a `Gtk.Image`, is chosen with the "..." button in its row: a stock icon in one of the GTK sizes or a picture embedded into the project. Choosing an icon switches the button to `TextAndIcon`. "Add your own..." copies a file into the project folder you choose and adds it to the csproj as an `EmbeddedResource`; the csproj is changed at once and is not affected by undo. A new picture is drawn immediately, but the program sees it only after a build. A project picture is shown in its own size, so prepare it as 16x16 or 24x24 for buttons
- The tabs in the middle show the same view in three ways: Design is the picture, Stetic is its markup in `gui.stetic`, Code is the code generated from that markup. Both texts are read-only, include unsaved changes and scroll to the selected element. Ctrl+F searches in them. Unsaved changes are shown right in the text: green lines with "+" are added, red lines with "-" are removed, the arrows go from change to change. The markup is compared with `gui.stetic` on disk and the code with the code file, so the Code tab shows what saving will change. Renumbered `wN` variables are not marked
- A `Gtk.Button` or `Gtk.ToggleButton` gets contents of its own instead of a text when its `Type` is `Custom`, a `Gtk.CheckButton` or `Gtk.RadioButton` when its `HasLabel` is `False`: an empty place for one element appears in it. The text comes back with another `Type` or with `HasLabel` set to `True`, and the contents are deleted
- A new control of a library gets the first values of all its own properties (`0`, `False` and so on), as in MonoDevelop. The properties, their order and which texts are translatable come from `objects.xml` of the library, or from the attributes `ToolboxItem`, `Category`, `Browsable` and `Localizable` of the class if there is no such file
- Controls are grouped by category (the `Category` attribute of the class or `objects.xml` of the library, as in the MonoDevelop palette) or by namespace. Icons come from `objects.xml`; without one a simple outline is shown. Classes without a category are in the Other group
- Empty slots of boxes, tables and other containers are hatched and shown in the tree. Controls can be dropped, pasted or added into them with a double click. A deleted or moved element leaves an empty slot, Del on the slot removes it, and the last slot is removed together with its container, as in MonoDevelop. In a box a slot, and in a notebook a page, is added from the context menu. The running program has no such slots, so clear "Show empty slots" to see the exact layout
- In a property field Enter applies the value, Shift+Enter inserts a line break, Esc restores the previous value, ✕ returns the value of a new control or removes the property from the markup
- Ctrl+Z, Ctrl+Y, Ctrl+X, Ctrl+C, Ctrl+V, Del
- Ctrl+S writes `gui.stetic` and the code of the changed views only

The code is always generated from the markup, and manual edits in it are replaced. If `gui.stetic` has changed on disk, changes of other views are merged with yours, and for the same view you choose which version to keep.

After an unexpected error the designer stays open so that you can save, and writes the details to `%TEMP%\GtkSharpSteticDesigner-errors.log`.

The method of an event handler still has to be added to your partial class by hand.

Renaming:
- A view gets its new name in all parts of its class with their constructors, in all code of the solution that uses it, in its markup and in the views that contain it, in its generated file, and in the names of the files `OldName.cs` and `OldName.*.cs` together with their lines in the csproj files. A file with another name keeps it, and the namespace does not change
- "Find changes" only reads and shows every file with the lines that will change. In a solution as big as Sample it takes up to half a minute. "Rename" writes all files or none, and Undo does not take it back
- The code is read by the C# compiler (Roslyn), so other things with the same name stay as they are. Comments, texts and code switched off by `#if` are listed separately and change only if you select them
- Nothing is written if the name is taken, if the code would get new compile errors, or if a file has changed since the list was made. Save the files that are open in the IDE before you rename
- The designer warns about a view of a submodule, because other solutions may use it, and about a view that Some MVVM libraries can find for its view model by the name
- Until the project is built, the designer remembers the new name in memory and uses the built class with the previous one. If the designer is started again before the build, views with this control say that its type was not found
- New names of elements and event handlers are entered in the properties as before. If the code written by hand uses them, saving shows what changes there and writes it together with the view. "Save without changing the code" leaves that code as it is. A handler method gets the new name only when no other event uses the old one
- The compiler works in a separate process, `rename/stetic-rename.exe`, only while it searches. Roslyn is under the MIT license, the text is in `licenses`

Starting from an IDE:
- Visual Studio: Tools, External Tools, arguments `"$(SolutionDir)$(SolutionFileName)" "$(ItemPath)"`
- Rider: Settings, Tools, External Tools, arguments `"$SolutionPath$" "$FilePath$"`

The picture is drawn by a separate 32-bit process, `render/stetic-render.exe`, with the installed GTK# 2.12.45. It does not create classes of the project itself; nested views are drawn from their markup.

The icon of the program is `src/GtkSharpSteticDesigner.App/Icon/app.ico`. It is drawn by `make-icon.ps1` next to it and does not use the GTK logo, which is a trademark of the GNOME Foundation.

## Agents

`stetic-mcp.exe` lets an agent work with the open designer window through the Model Context Protocol. To connect one, choose Tools > Connect agent... in the designer:

- For Claude Code press "Connect". The designer runs `claude mcp add --scope user stetic-designer`, and "Disconnect" removes it. A connection made by hand with another path is offered to be updated. Chats that are already open do not see the server
- For other agents copy the ready settings (JSON or TOML)

Each start of the designer copies the server to `%LOCALAPPDATA%\SteticDesigner\mcp`, so the connection does not depend on where the designer is, and survives its updates. The agent starts the server itself. This folder and the name `stetic-designer` are older than the present name of the program and stay as they are, so that connections made before keep working.

How it works:

- The agent works with what the user has opened. It does not open solutions and does not start the designer. If several windows are open, it has to choose one
- It reads the list of views, the structure, the properties, the markup, the generated code and the picture, also of views that are not on the screen, and does not switch the view of the user
- `edit_view` makes all operations of a call or none. Calls with the same task are one step of undo until the user edits the view. Names and values are checked, so a mistyped property is an error
- Edits stay unsaved. The bar at the bottom shows the connected agent and the views it has changed. The agent can save and create views only while "Let agents save changes and create views" is selected in Tools > Connect agent... or in the bar. The setting is remembered and is off at first. Saving also works only if no other views have unsaved changes, and only if saving does not remove handlers or elements from the code
- `create_view` makes a widget, a dialog or a window with its class. Like File > New view, it writes to disk at once and cannot be undone
- If the code file of a view differs from the markup, the agent cannot edit the view until the user presses "Review..." and agrees
- The server and the window talk through a named pipe that only programs of the same user on the same computer can open. Nothing goes over the network. The agent itself sends what it reads to its model, as it does with source files
- The protocol is implemented here without packages (`McpServer.cs`): version 2026-07-28, and also 2024-11-05 to 2025-11-25 for older clients

## Tests

`dotnet test`. Conformance with the original is checked on a snapshot of Sample in `tests/GtkSharpSteticDesigner.Tests/Fixtures`. Known differences and their reasons are in `*.known.txt`, and any change of this list fails the test.

Drawing of all views and the window are tested on a built Sample, which is only read. The `SAMPLE_PROJECT` variable sets another path; without the project these tests are skipped.

- Update the snapshot: `python -I tests/make-fixtures.py <stetic.exe> <project folder> <name>`
- Accept a new list: `python -I tests/accept-differences.py <name>`, then fill in the reasons

## Reference generator

`reference` holds the original code generator of MonoDevelop, built without changes in its sources, to compare our code with. It is not a part of the designer and is built separately: `dotnet build reference/SteticReference`, tests are in `reference/SteticReference.Tests`.

- `stetic-reference generate <gui.stetic> <folder>` writes the code of the original and `saved.stetic`, the markup as the original saves it
- `stetic-reference batch <folder>` does the same for every `<name>.stetic` of the folder
- `stetic-reference catalog <file.xml>` lists the classes, properties and signals the original knows
- `stetic-reference apply <cases.xml> <answers.xml>` makes the same changes as the user does in the designer of MonoDevelop and writes the markup and the code after them

The original formats the code with the formatter of the IDE, which is not included. Compare the meaning of the code (`CodeComparer`), not its indentation. `ColorSelectionDialog`, `FileChooserDialog` and `FontSelectionDialog` fail in the original itself.

### The same changes in the original and here

`tests/GtkSharpSteticDesigner.ReferenceTests` does not depend on any project. `CaseBuilder` makes the examples from the catalog of the original: every control, property, event, packing property and command of containers, and also windows, menus, actions, icons and two libraries of the user, one with `objects.xml` and one without it. The answers of the original are saved in `Fixtures/answers.zip`. The tests compare:

- `code`: our code by the markup of the original with its own code
- `editing`: our markup after a change with the markup of the original after the same change
- `code after editing`: the code of both after that change
- `compilation`: what the compiler says about both codes with the real GTK#
- `original`: what the original does not allow or cannot do itself

Known differences are in `Fixtures/<kind>.known.txt`, the reasons in `<kind>.reasons.txt`. A line starts with `-` for what only the original has, `+` for what only we have, `*` for different values (original / ours), `~` for another order, `!` for a refusal. A new difference, one that is gone and one without a reason all fail the tests.

- Accept the current differences: `SAVE_KNOWN=1 dotnet test tests/GtkSharpSteticDesigner.ReferenceTests`
- Ask the original again (about a minute): `dotnet test reference/SteticReference.Tests --filter AnswerTests`, with `SAVE_ANSWERS=1` it saves the new answers. Needed after any change of `CaseBuilder`.
- `src/GtkSharpSteticDesigner.Core/Templates/Controls.xml` tells the editor what the original knows about controls: the order of properties, values that are not written, stretching and new controls. It is made of the answers: `SAVE_CONTROLS=1 dotnet test tests/GtkSharpSteticDesigner.ReferenceTests --filter DescriptionsOfControls`. Do it after new answers

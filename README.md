# GtkSharpSteticDesigner

**A visual designer of Stetic views (`gui.stetic`) for GTK# 2 projects on Windows. It works without MonoDevelop.**

> **Beta, version 0.1.** The designer may contain errors, and its behavior may change. Keep your projects under version control and review the changes before you commit them.

![The designer with a dialog of the sample project](docs/designer.png)

## What it is for

GTK# 2 applications made in MonoDevelop keep their windows, dialogs and widgets in `gui.stetic`, and the C# code in `gtk-gui` is generated from it. The only designer for these files was a part of MonoDevelop, which is no longer developed. This program replaces that part: it opens the same files, shows and edits the views, and generates the same kind of code, so that the project itself can be developed in Visual Studio, Rider or any other IDE.

## Features

- **Visual editing.** Views are drawn by the real GTK#. Drag controls from the palette, edit properties and events, menus, toolbars and icons, with undo and redo
- **Whole solutions.** All projects with views are open at once, with search, tabs, git marks and an alert when the code of a view does not match its markup
- **Your own controls.** Controls of your libraries appear in the palette, with their properties and events
- **Create, rename and delete views** together with their classes, the project file and the code that uses them
- **Preview** of a view as a real GTK window with made up data
- **Markup and code** next to the picture, with unsaved and uncommitted changes highlighted
- **Command line** to check that the code matches the markup and to generate it
- **AI agents** can work with the open window through the Model Context Protocol

All features are described in the [guide](docs/guide.md).

## Requirements

- Windows
- .NET Framework 4.8
- [GTK# for .NET](https://www.mono-project.com/download/stable/) 2.12.45. Other versions have not been checked

## Getting started

Download the archive from [Releases](https://github.com/Enzogord/GtkSharpSteticDesigner/releases), unpack it to any folder and start `GtkSharpSteticDesigner.exe`. The programs are not signed, so Windows may warn about an unknown publisher.

Open a solution (`.sln`) or a project (`.csproj`). Build your own project first: the controls are read from its libraries.

1. Double-click a view in the list on the left
2. Change it on the picture or in the panels on the right
3. Press Ctrl+S. The designer writes `gui.stetic` and the generated code

`gui.stetic` is the only source of truth: manual edits in the generated files are replaced.

The command line tool is `cli/stetic.exe`:

```
stetic check <solution.sln>
stetic check <project> [view]
stetic generate <project> <view>
```

Errors and suggestions are welcome in [Issues](https://github.com/Enzogord/GtkSharpSteticDesigner/issues).

To start the designer from Visual Studio or Rider and to connect an agent, see the [guide](docs/guide.md).

## Limitations

- Only GTK# 2 and only Windows
- Action groups shared by the whole project are shown but cannot be edited
- A new property or a new control class appears after the library with it is built
- Creating, renaming and deleting views is written to disk at once and cannot be undone in the designer

## Development

The .NET SDK and GTK# have to be installed:

```
git clone https://github.com/Enzogord/GtkSharpSteticDesigner.git
cd GtkSharpSteticDesigner
dotnet build -c Release
```

The designer is built into `src/GtkSharpSteticDesigner.App/bin/Release/net48`, the command line tool into `src/GtkSharpSteticDesigner.Cli/bin/Release/net48`. `make-release.ps1` makes the archive of a release from the last commit.

| Project | What it does |
|---|---|
| `GtkSharpSteticDesigner.Core` | Reads and edits the markup, generates the code |
| `GtkSharpSteticDesigner.App` | The window, WPF |
| `GtkSharpSteticDesigner.Render` | Draws views with GTK#, a separate 32-bit process |
| `GtkSharpSteticDesigner.Rename` | Finds and changes the code that uses a view, Roslyn |
| `GtkSharpSteticDesigner.Mcp` | The server for agents |
| `GtkSharpSteticDesigner.Cli` | The command line tool |

Run the tests with `dotnet test`. Everything in the repository is written in English: interface, messages, comments, tests, documentation and commit messages.

## License

MIT, see [LICENSE](LICENSE). The generator and its templates follow Stetic, the designer of MonoDevelop, which is also under the MIT license. Its notice and the licenses of the libraries are in [licenses](licenses). GTK# and GTK+ are installed separately and are under the GNU LGPL.

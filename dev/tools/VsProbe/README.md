# VsProbe

A development tool that operates and reads a real Visual Studio from outside. Use it after changing the MSBuild part of the instrumentation package, to see that F5 starts from the expected output folder and that Hot Reload and Edit and Continue work. `dotnet build` alone does not show this: Visual Studio decides by itself what to build and where to start from.

It needs Windows and Visual Studio 2026 or later with the .NET workload, so it is not part of the automated tests.

```bash
# 1. Start Visual Studio with its own settings, and keep the pid that is printed
dotnet run --project dev/tools/VsProbe -- launch --file <solution>

# 2. Operate it. One call is one operation, and Visual Studio stays open between calls
dotnet run --project dev/tools/VsProbe -- startup --pid <pid> --project App
dotnet run --project dev/tools/VsProbe -- debug start --pid <pid>
dotnet run --project dev/tools/VsProbe -- output --pid <pid>
dotnet run --project dev/tools/VsProbe -- shot --pid <pid> --out <png>

# 3. End it
dotnet run --project dev/tools/VsProbe -- kill --pid <pid>
```

## Principles

- **The real mouse and keyboard are not used**, so the human can keep working on the same screen. Everything goes through window messages, UI Automation patterns and DTE (the automation object of Visual Studio). The single exception is `front`, which presses Alt once, because Windows does not let a background process take the foreground otherwise
- **`kill` only takes a pid.** Never end Visual Studio by name: the one the human is using would go down too
- **The settings are separate from the everyday ones**: `launch` passes `/rootSuffix` (`RtdProbe` by default. `--suffix` changes it)
- **Files go where `--out` says.** There is no default folder. Choose one outside the repository

## Commands

Run it without arguments for the options of each command. The exit code is 0 on success, 1 on failure, and 2 when the command line is wrong.

| Command | What it does |
|---|---|
| `launch` | Starts Visual Studio (the latest one that vswhere finds, or `--devenv <path>`) and prints its pid |
| `kill` | Ends the process of the pid at once. Unsaved edits are lost |
| `windows` | Lists the visible windows of the process (handle, title, class, rectangle) |
| `resize`, `front` | Sets the size of a window / brings it to the front |
| `close --any <title part>` | Closes the first window with that title **in any process** (such as a console that debugging opened). Give enough of the title to match only that window |
| `shot` | Saves a window as PNG, even when it is covered. `--popups` adds the open menus and lists, and `--any <title part>` captures a window of another process |
| `tree` | Prints the UI Automation tree. Use it to find the `--name`, `--id` and `--class` of an element |
| `wait` | Waits until an element appears (`--gone`: disappears) |
| `invoke`, `expand`, `collapse`, `settext` | Operates an element through its UI Automation pattern |
| `click` | Clicks the center of an element with window messages, for an element that supports no pattern |
| `keys` | Sends characters and keys to the window (`--focus`: to the part that has the keyboard focus) |
| `open` | Opens a solution or a file |
| `startup` | Sets the startup project by its name |
| `config` | Prints the active solution configuration and all that the solution offers |
| `output` | Prints a pane of the Output window (`--pane <name part>`). Without `--pane`, prints the names of the panes and the Build pane |
| `debug` | `start`, `stop`, `break`, `continue`, `stepover`, `stepinto` |
| `bp`, `eval` | Sets a breakpoint (`--cond` for a condition) / evaluates an expression while stopped |
| `code` | Replaces the whole text of a file in the editor and saves it. Visual Studio treats it as an edit made by typing |
| `caret` | Moves the caret of the active document |
| `dte`, `cmds` | Runs any command of Visual Studio by its name / lists the names and whether they are available now |

## Known pitfalls

- **DTE rejects calls while Visual Studio is busy.** The tool retries for about 20 seconds. Right after `launch`, DTE is not registered yet and the command fails at once, so wait and call again
- **The first launch with a new suffix stops at first-run dialogs** (sign-in, then the choice of settings), and DTE is not available until they are closed. Look with `tree`, and press the buttons with `invoke --id` (NotNowLink skips the sign-in, then FinishButton starts Visual Studio)
- The solution loads after the window appears. `startup` prints the projects loaded so far when it does not find the name
- `debug start` returns before the build ends and the app runs. Wait for what the app writes, or read `output`
- Some menus and drop-downs open only when the window is in front. If `expand` shows nothing, call `front` first
- Element names and pane names are in the display language of Visual Studio. `--id` does not depend on the language
- `keys` only posts messages, so it says `ok` even when nothing took the keys (a window in the background may ignore them), and `--focus` may type into the source file in the editor. Check with `shot`. Prefer `code`, `settext` and `dte`
- An option value cannot start with `--`. Pass such code with `code --from <file>`

## Checking the instrumentation package

1. Run `dotnet dev.cs pack`, and create a sample solution outside the repository that references the package from the local feed: an app that keeps running and writes a line every second to a file next to its DLL, and a library it references. Switch the request for instrumentation on
2. `launch` with the solution, `startup --project App`, `debug start`. The app runs from `bin\Rtd\Debug\<tfm>\`, and its DLL contains the embedded resource name `ProjectInstrumentationMap.json.gz`
3. While it runs, change a string with `code`, then run the command Debug.ApplyCodeChanges with `dte --cmd`. The running app writes the new string (Hot Reload)
4. `debug break`, change the string again with `code`, `debug continue`. The app writes the new string (Edit and Continue)
5. `debug stop`, switch the request for instrumentation off, and `debug start` again without reopening the solution. The app runs from `bin\Debug\<tfm>\`, and the DLL is not instrumented
6. Repeat with a `.sln`, when the first round used a `.slnx`

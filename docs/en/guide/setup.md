<!-- translation-of: docs/ja/guide/setup.md @ f7115b6aa732b32e232823ffe97f517932cef56c -->

# Installing and configuring RealtimeDebugger

This guide explains how to install RealtimeDebugger and lists its settings. For the shortest procedure, see [Getting started](../../../README.md#getting-started) in the README. To try the features, see [Getting started with RealtimeDebugger](getting-started.md).

RealtimeDebugger has two parts.

| Part | Where to install it | What it does |
|---|---|---|
| The debugger (command `rtd`) | Your development PC | Shows the screen and saves records |
| The instrumentation package | The project of the program you want to examine with RealtimeDebugger (the **debuggee**) | Inserts observation code into the compiled DLL during the build (**instrumentation**). It does not change your source files. |

## What you need to install RealtimeDebugger

- The .NET 10 SDK or later on both the PC where you build and the PC where you run the debugger
- A browser to open the debugger's screen (Chrome or Edge)
- Unity 6 or later if you use RealtimeDebugger with Unity

See [Environments and constraints](environments.md) for the requirements for each environment where the debuggee runs.

## Install and start the debugger

```
dotnet tool install -g RealtimeDebugger --prerelease
rtd
```

Start the debugger from inside the debuggee's repository. The debugger's screen opens in your browser at `http://localhost:5710/`.

- **The `.rtd/` folder**: The debugger saves the observation configuration and records here. It looks for `.rtd/` in the current folder and then in each parent folder. If it finds none, it creates one at the root of the git repository. If you are not in a git repository, the debugger creates `.rtd/` in the current folder only if that folder contains a solution. To use another location, add `--root <folder>`.
- **Files the debugger writes at startup**: It writes `.rtd/instrument.props`, which turns instrumentation on or off, and `.rtd/SKILL.md`, the skill file for AI agents (see [Let an AI agent use RealtimeDebugger](#let-an-ai-agent-use-realtimedebugger)).
- **How to stop the debugger**: Closing the browser tab does not stop the debugger. Press Ctrl+C in the terminal where you started it, or stop it from the menu on the toolbar.
- **Ports**: The debugger uses port 5710 for the screen and port 5700 for connections from the debuggee. Run `rtd --help` to see the options, including how to change the ports.
- **Logs**: At startup, the debugger prints the location of its own log in the terminal.

## Instrument a .NET app

Add the package to the project you want to examine. The build instruments only the projects you add the package to directly.

```
dotnet add package RealtimeDebugger.Instrumentation --prerelease
```

Leave the configuration at Debug and build and run as usual (`dotnet run` or F5 in Visual Studio). When the build instruments a project, it prints a line containing `is instrumented`. Otherwise, it prints `is not instrumented` and the reason.

- The output of an instrumented build goes to a separate folder, `bin/Rtd/Debug/`. The build never puts instrumented DLLs in the usual `bin/Debug/` folder.
- The configuration stays at Debug, so conditions such as `#if DEBUG` work as usual.
- The debuggee connects to `ws://localhost:5700/ws`. To use another address, set the environment variable `RTD_OBSERVATION_URL`.
- If you specify a version range such as `0.1.0-*`, a project you have already restored keeps its version even when a newer one becomes available. Run `dotnet restore --force-evaluate` to switch to the new version.
- The debugger identifies a project by its path relative to the folder that contains `.rtd/`. If you build when no folder above the project contains `.rtd/`, the build issues a warning, and you cannot specify that project in the observation configuration. Start the debugger first to create `.rtd/`.
- When a project that is not instrumented, such as a test project or a tool, references an instrumented project, it receives the DLL from before instrumentation. You do not need to configure anything in the referencing project.
- The package contains the tool that instruments your project in two forms. The Native AOT form is an executable compiled to machine code ahead of time, and the build uses it on Windows x64 and Linux x64. On other platforms, the build uses the form that `dotnet` runs. Both forms write the same DLL. The only difference is time: the form that `dotnet` runs takes about one second longer per project.

### Turn instrumentation on or off with `.rtd/instrument.props`

The first time you start the debugger, it creates this file with instrumentation on. You can put only the following three values and comments in the file.

```xml
<Project>
  <PropertyGroup>
    <RtdbAuto>true</RtdbAuto>
    <RtdbOnly></RtdbOnly>
    <RtdbExcept></RtdbExcept>
  </PropertyGroup>
</Project>
```

| Value | What to enter | Effect |
|---|---|---|
| `RtdbAuto` | `true` or `false` | Set it to `false` to turn instrumentation off |
| `RtdbOnly` | Project names separated by `;` | The build instruments only the projects you list. If you leave it empty, the build instruments every project you added the package to, except test projects. To instrument a test project, list its name. |
| `RtdbExcept` | Project names separated by `;` | The build excludes the projects you list from instrumentation |

- This file contains only local settings, and Git ignores it. If you delete it, the debugger creates it again the next time you start it.
- If you put anything other than the three values and comments in the file (other elements, attributes, or `$(...)`), the build ignores the file and issues warning `RTDB004`. This prevents the build from executing instructions in the file.

For some builds, including Release builds, publish, CI builds, and tests, this file alone does not turn on instrumentation. For the list, see [Which builds are instrumented](environments.md#which-builds-are-instrumented).

### Switch instrumentation on or off for one build

Add `-p:RtdbInstrument=true` to the build command to turn instrumentation on for that build, regardless of the values in the file or the build configuration. Add `-p:RtdbInstrument=false` to turn it off.

```
dotnet run -c Release -p:RtdbInstrument=true
```

## Instrument a Unity app

1. In the Package Manager, choose **+** → **Install package from tarball...** and select the distributed `com.prota-p.realtimedebugger-<version>.tgz`
2. Start the debugger from inside the repository (`rtd`)
3. In Player Settings, under Resolution and Presentation, turn on **Run In Background**
4. Press **Play**

The package automatically instruments your scripts each time Unity compiles them.

- **What the package instruments**: It instruments scripts under `Assets/` (scripts without an asmdef and assemblies with an asmdef). It does not instrument Editor code, packages, or Unity itself.
- **How long it takes**: The package contains the instrumentation tool in the same two forms as for a .NET app (see [Instrument a .NET app](#instrument-a-net-app)). Where Unity uses the form that `dotnet` runs, instrumentation takes about one second per assembly each time Unity compiles it. If instrumentation fails, the Console shows the reason as a compile error.
- **If the Console says it cannot find `dotnet`**: Write the full path of the `dotnet` executable on one line in `UserSettings/RealtimeDebugger/dotnet-path.txt` in your Unity project.
- **Player builds**: The package does not instrument Player builds by default. To instrument them, add `RTD_INSTRUMENT_PLAYER` to the scripting defines (Scripting Define Symbols in Player Settings, or `BuildPlayerOptions.extraScriptingDefines`). You can observe an instrumented Player even if you move it to another PC. To change the address it connects to, set the environment variable `RTD_OBSERVATION_URL` on the PC where you run the Player.

## Let an AI agent use RealtimeDebugger

The debugger writes `.rtd/SKILL.md` each time it starts. This skill file, written in English, explains how an AI agent can place Tracepoints through the HTTP API and how it can read the records.

To tell the AI agent to read this file, add a line like the following to the file in your repository that gives instructions to AI agents (such as `CLAUDE.md` or `AGENTS.md`).

```
To investigate how the program runs, use RealtimeDebugger: read and follow .rtd/SKILL.md.
```

- Have the AI agent read the file in `.rtd/` rather than copying it elsewhere. Each time the debugger starts, it rewrites the file with the instructions for that version, so the instructions stay current when you upgrade the tool.
- Write your own notes in a file with a different name in `.rtd/`. If the debugger finds a `SKILL.md` it did not write, it moves that file to `SKILL.previous.md` before writing `SKILL.md`.

## Instrumentation errors and warnings from the build

These checks prevent you from distributing instrumented DLLs by accident.

| Code | When it appears | What to do |
|---|---|---|
| `RTDB001` (error) | You requested instrumentation, but an override of the intermediate output folder setting would put an instrumented DLL in the usual `obj/` folder | Stop overriding the setting named in the message, such as `IntermediateOutputPath` |
| `RTDB002` (error) | Publish or pack would include an instrumented DLL, but you did not specify `-p:RtdbInstrument=true` for that build | Publish without instrumentation (`-p:RtdbInstrument=false`). If you want to include an instrumented DLL, add `-p:RtdbInstrument=true`. |
| `RTDB003` (warning) | Publish or pack includes an instrumented DLL because you passed `-p:RtdbInstrument=true` | If you intended this, you do not need to do anything |
| `RTDB004` (warning) | The build ignored `.rtd/instrument.props` because it contains something other than the three values and comments | Correct the file. You can also delete it and restart `rtd` to create it again. |

When the build cannot start the Native AOT form, it prints a message that contains `the ahead-of-time rewriter could not run here`. This happens, for example, when a security setting of the PC blocks the executable. The build does not stop: it instruments the project with the form that `dotnet` runs. Unity shows the same information as a warning in the Console.

If the message appears on every build, add `-p:RtdbUseNativeTransformer=false` to the build command, or set the same value in the project file. The build then uses the form that `dotnet` runs from the start.

## What instrumented builds and records contain

- **An instrumented build includes a copy of the source code.** The debugger uses it to show the code on the screen. Anyone who receives the build also receives the source code. Use instrumented builds only for development, not in production. To leave out the copy, add `-p:RtdbEmbedSourceSnapshot=false` to the build command. The build does not rewrite a DLL that is already instrumented, so the option takes effect when the project compiles again (for example, with `dotnet build --no-incremental`).
- **You can observe an instrumented build after you copy it to another PC.** When the debuggee connects to the debugger, it sends the build-time source code and the statement locations.
- **Records can contain secrets.** If the code you observe handles passwords or connection strings, their values remain in `.rtd/session/` and `.rtd/recordings/`. Git ignores both folders. (You can commit `.rtd/config/`, the folder for the observation configuration.) Check the contents of a record before you give it to anyone, and do not place Tracepoints on statements that handle secrets.

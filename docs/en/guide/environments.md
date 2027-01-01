<!-- translation-of: docs/ja/guide/environments.md @ 7a65f9aacd5e8d3a1655006e0c923cc40e0608b0 -->

# Environments and constraints

## Overview

This guide explains where RealtimeDebugger runs, what it cannot do, and which requirements you need to meet. For instructions, see [Getting started with RealtimeDebugger](getting-started.md) and [Installing and configuring RealtimeDebugger](setup.md). Constraints that we plan to address have a [backlog](../../ja/development/backlog.tsv) number (a number that starts with `B`).

### Terms used in this guide

| Term | Meaning |
|---|---|
| Debuggee | The program you examine with RealtimeDebugger |
| Heatmap | A view that colors the code that ran |
| Tracepoint | A point where the debuggee records values each time it runs a statement. An expression that it records is a Watch Expression. |
| Inspect | An operation that reads a value immediately, without waiting for the debuggee to record it |
| WaitPoint | A setting that makes a thread that reaches a statement wait for a specified time or until you release the thread |
| Freeze | An operation that saves the most recent records |
| Screenshot | A setting that makes the debugger capture the debuggee's window at regular intervals and add the images to the record |
| run | One execution of the debuggee |

### Supported environments and features

The table shows which features you can use in each debuggee environment (Yes = available, No = unavailable, Unverified = expected to work but not yet verified).

| Feature | .NET | Unity 6 or later | .NET Framework 4.7.2 or later (experimental) | Browser (Blazor WebAssembly) |
|---|---|---|---|---|
| Heatmap | Yes | Yes | Yes | Yes |
| Tracepoint | Yes | Yes | Yes | Yes |
| Inspect | Yes | Yes | Unverified | Yes |
| WaitPoint | Yes | Yes | Yes (waiting until you release the thread is unverified) | No |
| Freeze | Yes | Yes | Unverified | Unverified (B070) |
| `Screenshot` | Yes | Yes | Unverified | You can specify the window only by its title (B071) |

- RealtimeDebugger also supports debuggees that run on .NET 11, including those that use runtime async. We have verified this on Windows and Linux. macOS is unverified (B169).
- In Unity, you can use RealtimeDebugger in Play Mode in the Editor and in Players for which you enable instrumentation.
- .NET Framework is supported only on Windows.
- For the requirements for each environment, see [Constraints in Unity](#constraints-in-unity), [Constraints on .NET Framework](#constraints-on-net-framework), and [Constraints in the browser (WebAssembly)](#constraints-in-the-browser-webassembly).

The following conditions apply regardless of the debuggee's environment.

- In every environment, the machine you build on needs the .NET 10 SDK or later.
- The debugger's screen opens in a browser. We have verified it in Chrome and Edge. Safari and Firefox are unverified (B183).
- The debugger itself runs on .NET on Windows, Linux, and macOS.
- You can capture the screen (`Screenshot`) only on Windows.

### Which builds are instrumented

In the Debug configuration, the build instruments each project you add the package to. To switch instrumentation on or off, set `RtdbAuto` in `.rtd/instrument.props`.

| What you need to know | What to do |
|---|---|
| Debug builds stay instrumented after you close the debugger | Set `RtdbAuto` to `false` when you are not using RealtimeDebugger |
| The following are not instrumented: non-Debug configurations, publish and pack builds, CI builds, and builds where you specify the output folder with `-o` | To instrument such a build, add `-p:RtdbInstrument=true` to it |
| The build does not instrument a test project, even if you added the package to it | List the test project in `RtdbOnly`, together with the other projects you want to observe. For one build only, add `-p:RtdbInstrument=true`. |
| The build instruments even test projects if it cannot identify them as tests early in the build. One example is an MSTest project that does not use `Microsoft.NET.Test.Sdk`. | List the project name in `RtdbExcept` |
| `dotnet msbuild -t:Publish` and `-t:Pack` stop with error `RTDB002` | Add `-p:RtdbInstrument=false`. `dotnet publish` and `dotnet pack` do not stop. |
| The build does not instrument a project with `GeneratePackageOnBuild` set, even if you list it in `RtdbOnly` | To instrument it, add `-p:RtdbInstrument=true` |
| The build does not instrument a project that you have not added the package to, even if you list it in `RtdbOnly`. The build does not notify you of this. | Add the package to the project you want to observe |
| `.rtd/` applies to every project below it | Do not create `.rtd/` in a folder high up in the directory tree, such as your home folder |
| Visual Studio does not detect that you fixed the file that caused warning `RTDB004` | Reopen the solution |

### Code the build does not instrument and values you cannot see

| What you cannot do | Backlog number |
|---|---|
| The build does not instrument automatically generated code, such as code from a Source Generator | B026 |
| You cannot see what happens within a statement, such as which `case` the debuggee enters, whether evaluation short-circuits, or which branch of a ternary operator it takes | B025 |
| You cannot see constructor arguments or `this` at a field initializer statement. Initializers do not appear in Methods either. | B341, B002, B003 |
| In a Release build, you may not be able to distinguish a struct's initializers from statements in its constructor | — |
| The debugger does not observe methods you change with Hot Reload or Edit and Continue until you rebuild. It gives no warning. | B239 |
| The build does not instrument strong-named assemblies or assemblies for which the build does not produce a separate portable PDB file | B239 |
| Work that you hand off to another thread, for example with `Task.Run`, appears in Trace Log without a link to the point where you handed it off | B289 |
| Trace Log groups Trace Events by call and Loop Iteration for calls that start after you place a Tracepoint or WaitPoint. Calls already in progress stay ungrouped until they end (async methods and iterators: until they next resume). For a synchronous method with an infinite loop, move the loop body to a separate method and place the Tracepoint or WaitPoint there; its events are then grouped. | — |
| When you expand a value, some members do not appear: explicit interface implementations, members that return by `ref`, members of pointer types, and base class members hidden by a member with the same name in a derived class | B167, B166 |
| Inspect shows the value at the moment it reads it. Another thread may be changing the value at the same time. Reading a property can have side effects. | — |

For the detailed rules, see [計装の対象と制約](../../ja/reference/observation.md#計装の対象と制約) (in Japanese).

### Constraints on WaitPoint and Screenshot

- A WaitPoint stops only the thread that reaches the statement. It does not stop the whole debuggee (B046).
- You cannot step through code one statement at a time (B048).
- The debugger cannot capture a minimized window with `Screenshot`. You also cannot set it to capture the screen when execution reaches a particular statement.

## Constraints in Unity

For installation instructions, see [Instrument a Unity app](setup.md#instrument-a-unity-app). We have verified RealtimeDebugger with Unity 6000.5.

- **Enable `Run In Background`.** If you leave it off, Play Mode pauses as soon as you switch to the debugger's screen.
- Each time you press Play, the debugger records a new run. Running with Domain Reload disabled is unverified.
- A WaitPoint stops Unity's main thread. While the thread waits, you cannot use the Editor, but you can still use Inspect.
- If the main thread stops for a reason other than a WaitPoint, Inspect times out after about 1 second. You can use it again when the thread resumes.
- The build does not instrument the Player by default. The same section explains how to enable instrumentation. We have verified Windows Standalone (Mono and IL2CPP). For Android, see B161.
- IL2CPP builds strip unused code. Stripped members do not appear in values, and you cannot use them in expressions. With the default settings, the build keeps the members you write, including private ones.
- With IL2CPP, the debuggee may not find a type if you include the assembly name in the type name in an expression. Use the C# type name.
- The build does not instrument Editor code (B066).

## Constraints on .NET Framework

- Set `<DebugType>portable</DebugType>`. The build does not instrument older project formats with their default settings.
- You need Visual Studio 2017 or later.
- Projects that use packages.config work with the default template settings.
- We have verified console apps and Windows Forms apps (C# and VB) as debuggees.
- Unverified: Inspect, WaitPoints that hold a thread until you release it, Freeze, `Screenshot`, and ASP.NET.
- Unsupported: Web Site Projects, code inside `.aspx` files, Windows 7 and Server 2008 R2, .NET Framework versions earlier than 4.7.2, and Visual Studio 2015 or earlier (B338).

## Constraints in the browser (WebAssembly)

A debuggee that runs in a browser has only one thread, so you cannot use features that make a thread wait.

- **Do not place a WaitPoint.** A timed WaitPoint stops the debuggee, including its UI, for the specified time. If you set a WaitPoint to wait until you release the thread, execution does not resume until you close the tab.
- Keep the debuggee's tab in the foreground. The browser suspends background tabs, so observation stops too (B072).
- For `Screenshot`, specify the window by its title. You cannot specify it by process (B071).
- When you close the debuggee's tab, the debugger does not receive a notification that the run has ended (B074).
- Freeze is unverified (B070).

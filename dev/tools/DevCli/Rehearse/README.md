# rehearse — install the packages on a fresh Windows

`dotnet dev.cs rehearse <folder>` takes the two NuGet packages in `<folder>`, starts a fresh Windows Sandbox, installs them there the way [README.md](../../../../README.md) tells a user to, and checks that a new app is observed. It answers one question before a release: does a PC with none of our development tools get from the README to observed values?

```bash
dotnet dev.cs rehearse artifacts/pack/packages   # the packages of 'pack --release', or a folder with the 'nuget' artifact of a release dry run
dotnet dev.cs rehearse <folder> --player dev/unity/UnityDebuggee/Builds/harness-il2cpp   # also run an instrumented Unity Player there
dotnet dev.cs rehearse <folder> --keep           # leave the Sandbox open, with the debugger and the app running, to look at the screen
```

One run takes about two minutes. The exit code is 0 when every step passed, 1 when a step failed, and 2 when the command could not start (no Windows Sandbox, or the folder lacks a package).

## What it needs

- Windows 11 24H2 or later with the Windows Sandbox feature, which brings the `wsb` command. Turn it on as an administrator and restart: `Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All`
- Inside a virtual machine, the host must first expose virtualization to it (nested virtualization; on Hyper-V it is a processor setting of the machine, changed while the machine is off)
- A network connection: the Sandbox downloads the .NET SDK and the packages' dependencies
- `<folder>` holds one `.nupkg` of `RealtimeDebugger` and one of `RealtimeDebugger.Instrumentation` (the newest of each is taken)

GitHub's runners have no Windows Sandbox, so CI does not run this. A person or an agent runs it before a release.

## What it does

1. Copies the packages and the script of the steps into `artifacts/rehearse/in/` and recreates `artifacts/rehearse/out/`
2. Starts a Sandbox (`wsb start`) that sees `in/` read-only and can write to `out/`, and connects a window to it (`wsb connect`). Connecting is what logs the Sandbox's user on; the steps run as that user, as a user's install does
3. Runs the steps inside (`wsb exec`), prints each step with `ok` or `NG`, and stops the Sandbox (`wsb stop`)

It stops only the Sandbox it started, by the id `wsb start` returned, also on Ctrl+C. With `--keep` it prints the id and the command that stops it.

The steps inside the Sandbox:

| Step | What is checked |
|---|---|
| Install the .NET 10 SDK | the SDK line the README names as the minimum is there |
| `dotnet tool install -g RealtimeDebugger --prerelease`, then `rtd` in a new solution folder | the tool installs, starts, and creates `.rtd/` with `instrument.props` |
| `dotnet add package RealtimeDebugger.Instrumentation --prerelease`, then `dotnet build` | the build says `is instrumented`, has no warning, did not fall back from the rewriter compiled ahead of time, and writes to `bin\Rtd\Debug` |
| `dotnet run` | the app connects to the debugger |
| Place a Tracepoint with an expression through the Control API | it is accepted, ticks are observed, and the value of the expression is recorded |
| With `--player`: start the Unity Player without a window | the Player connects to the debugger as another run, and its ticks are observed |
| `POST /api/shutdown` | the debugger stops (skipped with `--keep`) |

`--player <folder>` takes a Player built with instrumentation on this PC ([UnityHarness](../../UnityHarness/README.md) `build-player`; Mono or IL2CPP). The Sandbox sees the folder read-only and runs the Player from there. It checks what [dev/unity](../../../unity/README.md)「Building the Player」 says: a Player copied to another PC can be observed, because it carries its Map and source. The Player was built with the Unity package of the working tree, not with the packages in `<folder>`.

The logs of every command are in `artifacts/rehearse/out/` (`progress.log` grows while it runs; `result.json` holds the steps).

## What it does not check

- **The screen.** The checks go through the Control API. Run with `--keep` and look at the debugger's window in the Sandbox
- **The SDK installer.** The steps install the SDK with Microsoft's `dotnet-install.ps1`, which unpacks a zip, because the installer (`.exe`) takes about 40 minutes inside the Sandbox. That script does not change `PATH`, so the steps add the SDK's folder and the folder of dotnet tools themselves. Whether the installer puts both on `PATH` is not checked here
- **The Unity Editor**: installing the Unity package into a project and instrumenting on compile need an Editor, which a Sandbox that is thrown away each time cannot keep. That is the real-environment test `UnityPackageTests`, on a PC with Unity
- A PC whose security settings stop the rewriter compiled ahead of time

## Why the steps are a PowerShell script

The entry point has no shell scripts ([DevCli](../README.md)), with this one exception: a fresh Windows has no .NET until the steps install it, and Windows PowerShell is what is there. The script (`rehearse.ps1`, next to this file) is embedded in the entry point and written into `in/` at each run.

- It is ASCII only: Windows PowerShell 5.1 reads a file without a BOM in the ANSI code page
- It runs each command through `cmd /c` with the output redirected: Windows PowerShell 5.1 turns a line on standard error into an error when PowerShell itself redirects the output
- It keeps the debugger's Access Token in a variable and writes it to no log

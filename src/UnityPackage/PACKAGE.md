# RealtimeDebugger for Unity

Instrumentation for RealtimeDebugger in Unity.
Right after Unity compiles your scripts, an ILPostProcessor rewrites the game assemblies, so that the debugger (the `RealtimeDebugger` tool, command `rtd`) can watch the game while it runs.
It shows which code runs (heatmap), values at chosen statements (tracepoints), and pausing the flow (wait points). Your scripts are not changed.

This is an alpha; versions may break each other.

## Requirements

- Unity 6 (6000.0) or later. Checked on 6000.5
- The .NET 10 SDK or runtime on the machine that runs the Editor. The rewriter runs as `dotnet <dll>` in another process, because the .NET shipped with Unity cannot run it
- The debugger: the .NET tool `RealtimeDebugger` of the same version (command `rtd`)

## Install

1. In the Package Manager window, choose **+** → **Install package from tarball...** and pick `com.prota-p.realtimedebugger-<version>.tgz`.
   This writes a line like the following to `Packages/manifest.json`; you can also write it yourself.
   A relative path is resolved from the `Packages/` folder

   ```json
   "com.prota-p.realtimedebugger": "file:../rtd/com.prota-p.realtimedebugger-0.1.0.tgz"
   ```

2. Start the debugger from inside the repository: `rtd`
3. Turn on **Run In Background** (Player Settings → Resolution and Presentation). Without it, Play Mode pauses the moment you switch to the debugger's window
4. Press **Play**

To update, install the newer tarball the same way. To remove, remove the package in the Package Manager.

Scripts under `Assets/` are instrumented each time Unity compiles them. Player builds are not instrumented by default, so that a release build never connects to a debugger.

## Documentation

- [Instrument a Unity app](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/setup.md#instrument-a-unity-app): what is instrumented, what to do when `dotnet` is not found, and how to instrument Player builds
- [Constraints in Unity](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/environments.md#constraints-in-unity): what does not work in Unity

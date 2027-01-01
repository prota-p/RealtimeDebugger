# RealtimeDebugger.Instrumentation

Build-time instrumentation for RealtimeDebugger.
It rewrites the compiled assembly of the project that references it, so that the debugger (the `RealtimeDebugger` tool, command `rtd`) can watch the running app.
The debugger shows which code runs (heatmap), values at chosen statements (tracepoints), and pauses the flow (wait points). Your source files are not changed.

This is an alpha. Expect breaking changes between versions.

## Requirements

- .NET 10 SDK or later on the machine that builds (the rewriter runs as `dotnet <dll>` during the build)
- Apps on .NET 11 are supported, including ones built with runtime async (`<Features>$(Features);runtime-async=on</Features>`)
- The app itself may target any framework that supports .NET Standard 2.0. .NET Framework 4.7.2 or later (Windows, Visual Studio 2017 or later) is experimental: set `<DebugType>portable</DebugType>`, because only portable PDBs are instrumented

## Use

1. Add the package to the project you want to watch. Only projects that reference it directly are instrumented

   ```
   dotnet add package RealtimeDebugger.Instrumentation --prerelease
   ```

2. Install the debugger and start it at the root of your repository

   ```
   dotnet tool install -g RealtimeDebugger --prerelease
   rtd
   ```

3. Build and run your app as usual, in configuration Debug (`dotnet run`, or F5 in Visual Studio). The build prints `is instrumented` for each instrumented project, and the app connects to the debugger

The debugger's first start creates `.rtd/instrument.props`, which turns instrumentation on for Debug builds. Instrumentation stays on after you close the debugger, until you write `false` in `RtdbAuto` in that file. Release builds, publish, pack, CI builds, and test projects are not instrumented unless you ask for it.

## Before you share a build or a recording

- An instrumented assembly embeds a copy of the instrumented source files, so whoever gets the build also gets that source. Use instrumented builds for development, not production
- The debugger records runtime values and screenshots under `.rtd/`. Values such as passwords end up there when the code you observe handles them. Check a recording before you hand it to someone

## Documentation

- [Installing and configuring RealtimeDebugger](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/setup.md): the settings in `.rtd/instrument.props`, instrumenting one build, and the build errors `RTDB001` to `RTDB004`
- [Environments and constraints](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/environments.md): which builds are instrumented, and what cannot be observed

## License

Apache-2.0. The rewriter in `tools/` bundles third-party components, and its executables compiled ahead of time include the .NET runtime; their notices are in `tools/THIRD-PARTY-NOTICES.txt`.

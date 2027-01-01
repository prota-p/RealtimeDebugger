# RealtimeDebugger

Watch a running .NET app without stopping it.
It shows which code runs (heatmap) and values at chosen statements (tracepoints), lets you pause the flow (wait points), records what happened, and offers a Control API for AI agents.
The app is prepared at build time by the `RealtimeDebugger.Instrumentation` package.

Alpha: any version may break compatibility with the previous one.

## Requirements

- .NET 10 runtime or later. .NET 11 is not verified yet
- Screenshots are taken on Windows only

## Use

```
dotnet tool install -g RealtimeDebugger --prerelease
rtd
```

- Start `rtd` from inside the repository of the app. It looks for the nearest `.rtd/` folder above the current directory, and keeps its settings and session output there. If there is none, it creates one at the root of the git repository (or next to the solution in the current directory). `--root <dir>` points at another place
- At startup it writes `.rtd/instrument.props` if there is none. That file turns on instrumentation of the Debug builds of the projects that reference the package `RealtimeDebugger.Instrumentation`. Write `false` in its `RtdbAuto` to switch it off
- At startup it writes `.rtd/SKILL.md` (how AI agents read the output and use the Control API) for this version. Keep your own notes in another file there; a file there with that name that it did not write is kept as `SKILL.previous.md`
- The browser UI opens at `http://localhost:5710/`. Apps connect on port 5700. `rtd --help` lists the options
- Closing the browser tab does not stop the debugger. Stop it with Ctrl+C in its terminal, or with Stop in the UI toolbar
- The debugger's own log is written to `RealtimeDebugger/logs/` under the user's local application data (`%LOCALAPPDATA%` on Windows; one file per start; the newest 10 are kept). Its path is printed at startup

## Documentation

- [Getting started with RealtimeDebugger](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/getting-started.md): a short tour of the features
- [Installing and configuring RealtimeDebugger](https://github.com/prota-p/RealtimeDebugger/blob/main/docs/en/guide/setup.md): instrumenting an app, and letting an AI agent use the debugger

## License

Apache-2.0. Third-party notices are in `THIRD-PARTY-NOTICES.txt` next to the tool's files.

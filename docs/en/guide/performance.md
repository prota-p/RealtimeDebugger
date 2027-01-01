<!-- translation-of: docs/ja/guide/performance.md @ 7dad01b358cc15ef8ea528afbac3406287b96131 -->

# Performance overhead

This page shows measurements of how much slower an instrumented program runs and builds. All measurements were taken on one laptop. The ratios depend on what the program does and on the PC.

## Run time

The times below were measured with the program connected to the debugger and with no Tracepoint or WaitPoint placed.

| Program | Not instrumented | Instrumented | Ratio |
|---|---|---|---|
| One frame of a Unity game (with rendering) | 2.47 ms | 2.51 ms | 1.01x |
| One frame of the same game (without rendering) | 0.103 ms | 0.123 ms | 1.19x |
| A computation that calls `Fib(20)` 5,000 times | 190 ms | 1,126 ms | 5.9x |

An instrumented program records every statement it executes. The ratio is therefore larger for code that repeats many cheap statements, as `Fib(20)` does.

On .NET, recording a value with a Tracepoint takes about as long as writing a log entry. Recording 1,000 values took 0.46 ms with a Tracepoint and 0.40 ms with `ILogger`. On Unity, both a Tracepoint and `Debug.Log` take longer than that.

## Build time

The times below are for Debug builds of apps that consist of four projects. The package contains the tool that instruments a project in two forms: one compiled with Native AOT, and one that `dotnet` runs (see [Instrument a .NET app](setup.md#instrument-a-net-app)). On Windows x64 and Linux x64, the build normally uses the Native AOT form.

| App and kind of build | Not instrumented | Instrumented (Native AOT form) | Instrumented (form that `dotnet` runs) |
|---|---|---|---|
| A web app (about 6,700 lines), after editing one file | 2.6 s | 3.1 s (1.2x) | 3.6 s (1.4x) |
| The same web app, full build | 5.1 s | 6.7 s (1.3x) | 8.4 s (1.7x) |
| RealtimeDebugger (about 55,600 lines), after editing one file | 4.1 s | 5.6 s (1.4x) | 6.4 s (1.6x) |
| RealtimeDebugger, full build | 7.9 s | 11.8 s (1.5x) | 14.5 s (1.8x) |

The time instrumentation takes is roughly proportional to the number of statements. A build instruments only the projects it compiles again. In the "after editing one file" rows, that is one of the four projects. When nothing changed, the build time is almost the same as without instrumentation.

## If your program or build feels slow

- Remove Tracepoints from statements that run very often.
- For a .NET app, exclude the projects you are not investigating from instrumentation, or turn instrumentation off (see [Turn instrumentation on or off with `.rtd/instrument.props`](setup.md#turn-instrumentation-on-or-off-with-rtdinstrumentprops)).

## Measurement conditions

- **PC**: AMD Ryzen 5 7535HS (integrated graphics), 16 GB of memory, Windows 11, .NET SDK 11.0.101
- **Runs**: Each value is the median of five runs.
- **Unity**: A Windows Player (Mono) built with Unity 6000.5. Each value is the average over 1,000 frames with the frame rate cap removed.
- **Not measured**: Running with the debugger's screen open, Play Mode and script compilation in Unity, one frame of an IL2CPP game, and operating systems other than Windows

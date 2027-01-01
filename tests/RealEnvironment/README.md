# tests/RealEnvironment — real-environment tests

The layer that makes real the debuggee inside Unity (Play in the Editor, the Player) and the 3 stages of self-observation (viewing RTD with RTD). The meaning of the layers and how to choose one are in [testing.md](../../docs/ja/development/testing.md). Only the practices for writing real-environment tests are written here. Real environments that depend on the OS (the tests of capture on a real machine) are in the projects per OS in [tests/Platforms](../Platforms/). Real rendering and real input of the debugger UI are in the browser layer ([tests/Browser](../Browser/README.md)).

## How to run

- All are `[Fact(Explicit = true)]`, and in a normal test run they are only counted and do not run, because starting Unity and building the Player take minutes
- When you run them, narrow the target: `dotnet run --project tests/RealEnvironment/RealtimeDebugger.Tests.RealEnvironment.csproj -- -explicit only -class <fully qualified name>`

## Unity (`Unity/`)

Checks that observations reach the debugger from the debuggee inside Unity (Play in the Editor, the Mono / IL2CPP Player). No window appears (batchmode, `-nographics`), so the focus is not taken. How each test installs the package and what it checks are in the table of [dev/unity/README.md](../../dev/unity/README.md).

- Prerequisites: Unity (the version in `ProjectVersion.txt`. The location can be changed with the environment variable `RTD_UNITY_EDITOR`); for the IL2CPP tests, "Windows Build Support (IL2CPP)" and Visual Studio's "Desktop development with C++". The packages must have been assembled (`dotnet dev.cs unity sync` for `UnityObservationTests`, `dotnet dev.cs pack` for `UnityPackageTests`)
- The Unity tests run one at a time in the same collection (`UnityCollection`) (the Editor and the builds compete for the CPU, and they also share the debugger's port)
- `UnityPackageTests` makes a throwaway project outside the repository (a temporary folder). It does not pick up `.rtd/` of the RTD repository, and the ProjectStableKey is decided from the `.rtd/` at the root, the same as for users
- **Close an Editor that has the Unity project open before running them** (only one Unity can open the same project). The debugger app under development may stay open (the tests start one on a dedicated port)
- The debugger is started inside the test by assembling a `DebuggerHost`, and its port is passed to Unity and the Player with `RTD_OBSERVATION_URL`
- The Player tests start from the build (the first IL2CPP build takes about 6 minutes). Only the most recently built Player can be observed, so it is started right after the build
- The logs of Unity and the Player are in `artifacts/unity/`. The launcher restores the settings files that batchmode Unity rewrites after it ends (the Harness README)

## Self-observation (`SelfObservation/`)

Checks that the 3 stages of self-observation (the stimulus debuggee → the RTD under development → the observing RTD) work, and that values of the RTD under development can be read with a Tracepoint placed on the observing side (dev/docs/self-observation.md「Layout」).

- To start it, call the development entry point `dotnet dev.cs self-observe` as it is (`SelfObservationCli` in Harness). If the stable set does not exist it is made, so the first build takes a few minutes (about 35 seconds if the set exists)
- Stop a debugger started with `dotnet dev.cs debugger` before running it (the observer debugger of the set is published from the normal output). It uses the self-observation ports (5300, 5301, 5310), so also `down` one started by hand with `dotnet dev.cs self-observe up` first
- When it ends (even if it failed), it is stopped with `down`. The output of the scripts is in `artifacts/self-observe/logs/`

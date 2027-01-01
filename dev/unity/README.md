# Unity development environment

A development environment for running the debugger on Unity. Right after Unity compiles, an **ILPostProcessor** instruments the scripts in `Assets/`. The constraints are defined in [environments.md](../../docs/ja/guide/environments.md)「Unity 環境の制約」.

People do not touch the Editor to run the Unity debuggee (`UnityDebuggee`): it runs in batchmode.
The CLI that runs the Editor's Play and the Player without windows is `dev/tools/UnityHarness` ([README](../tools/UnityHarness/README.md)). The real-environment tests (all of them):

```bash
dotnet run --project tests/RealEnvironment/RealtimeDebugger.Tests.RealEnvironment.csproj -- -explicit only -namespace RealtimeDebugger.Tests.RealEnvironment.Unity
```

| Test | What it installs | What it checks |
|---|---|---|
| `UnityObservationTests` | `UnityDebuggee` with the package folder `unity sync` assembles | Editor Play, Mono and IL2CPP Players: Map, Tracepoint values, Inspect (including LINQ methods the game does not call, and the step limit), Execution Tree |
| `UnityPackageTests` | a fresh project in a temp folder with the tarball `pack` wrote (`artifacts/pack/packages/`) | the tarball is extracted to `Library/PackageCache/`, only `Assembly-CSharp` is instrumented, no `.meta` warning, and Editor Play reaches the debugger |

- **Close any Editor that has the project open first** (one project can be open in only one Unity)
- After changing the instrumentation runtime in `src/`, `src/UnityCodeGen`, `src/UnityPackage` or the rewriter, rebuild the package first
  - `dotnet dev.cs unity sync` for `UnityObservationTests`, `dotnet dev.cs pack` for `UnityPackageTests`
- A fresh project imports everything when first opened, so `UnityPackageTests` takes a few minutes
- Batchmode Unity rewrites settings files (`ProjectSettings/`, `Assets/Settings/`) itself; the launcher restores them to their content just before the start when it ends. Rewrites from building in the Editor GUI are not restored, so do not commit them

## Layout

| Path | Role |
|---|---|
| `UnityDebuggee/` | The Unity project. One scene: `Assets/Scenes/TankScene.unity` (a tank battle, the subject of the real-environment tests) |
| `UnityDebuggee/Assets/Scripts/` | Game scripts (tanks, enemies, shells, battlefield). They go into `Assembly-CSharp` and **are instrumented** |
| `UnityDebuggee/Assets/Editor/` | Editor tools: building the scene (`TankSceneBuilder.cs`) and the real-environment tests' Player build (`HarnessPlayerBuild.cs`). They go into `Assembly-CSharp-Editor` and are not instrumented |
| `UnityDebuggee/Assets/Tests/PlayMode/` | The Editor Play of the real-environment tests (a PlayMode test that loads the scene and waits; asmdef `RtdPlayModeTests`). Not instrumented and not in the Player |
| `UnityDebuggee/Assets/Harness/` | Fixed frame rate for the real-environment tests (only when the environment variable `RTD_TARGET_FRAME_RATE` is set; asmdef `RtdHarness`). Not instrumented |
| `UnityDebuggee/Packages/manifest.json` | Installs the instrumentation package from `artifacts/unity/` with `file:`, assembled by `unity sync` ([DevCli](../tools/DevCli/README.md)「unity sync」). Users install the same package from a tarball ([README](../../src/UnityPackage/PACKAGE.md)) |
| `RtdUnityPlugins/` | A packaging csproj that gets the instrumentation runtime's dependency closure with `dotnet publish` |

`UnityDebuggee/` is outside `dev/samples/` so that **the csproj files Unity generates do not inherit** the MSBuild instrumentation targets of [Directory.Build.targets](../samples/Directory.Build.targets) (instrumentation on the Unity side belongs to the ILPostProcessor).

## Environment

| Item | Value |
|---|---|
| Unity Editor | **6000.5.5f1** (Unity 6.5, a supported release; pinned by `ProjectSettings/ProjectVersion.txt`) |
| Install path | `C:\Program Files\Unity\Hub\Editor\6000.5.5f1` |
| Template | Universal 3D (URP). Built-In RP is deprecated in Unity 6.5, so not used |
| Script compilation | `netstandard2.1`, C# 9, the Editor is Mono (`ENABLE_MONO`) |
| Where the ILPostProcessor runs | The .NET 8 shipped with Unity (`Editor/Data/Tools/BuildPipeline/Compilation/Unity.ILPP.Runner/`). The rewriter runs on .NET 10 in another process |

## How instrumentation flows

1. Saving a script makes Unity compile the assemblies
2. The ILPostProcessor (`RtdILPostProcessor`) decides per assembly whether to instrument. It instruments `Assembly-CSharp` and user assemblies with an asmdef under `Assets/` (except Editor-only ones). Packages and Editor tools are left out
3. For a target, it writes the DLL and PDB to `Library/RealtimeDebugger/rtdg/<assembly name>/` and calls the rewriter in `Transformer~` with `dotnet <DLL>`. The rewriter embeds the Map and the build-time source in the DLL
4. The debugger registers it under the `ProjectStableKey` `dev/unity/UnityDebuggee/<assembly name>`

A failed instrumentation becomes a Unity compile error, and the Console shows the reason and how to fix it. About 0.9 seconds per assembly (measured on a small project, including starting the rewriter).

The rewriter needs .NET 10 (the .NET shipped with Unity cannot run it). `dotnet` is looked up on PATH and in the default install locations ([code-transformation.md](../../docs/ja/internals/code-transformation.md)「コード変換方式」).
If it says it cannot find one, write the full path of the `dotnet` executable on one line in `UnityDebuggee/UserSettings/RealtimeDebugger/dotnet-path.txt` (`UserSettings/` is not in git).

### Building the Player

The ILPostProcessor is also called for Player builds, but **does not instrument by default**. To instrument, add the scripting define `RTD_INSTRUMENT_PLAYER` (Scripting Define Symbols in Player Settings, or `BuildPlayerOptions.extraScriptingDefines`). Both Mono and IL2CPP can be observed.

- The rewriter works in `Library/RealtimeDebugger/player/rtdg/<assembly name>/`, separate from the Editor's folder. The Map and the build-time source are embedded in the Player's DLLs and sent at registration, so a Player copied to another PC can be observed
- The default connection target is `ws://localhost:5700/ws`; change it with the environment variable `RTD_OBSERVATION_URL`
- IL2CPP on Windows needs Unity Hub's "Windows Build Support (IL2CPP)" and Visual Studio's "Desktop development with C++" (MSVC and a Windows SDK)
- To get instrumentation logs, set the environment variable `RTD_INSTRUMENTATION_LOG` to an absolute file path (or `console`) before starting the Editor or the Player
- Building the Player makes Unity rewrite settings files in `Assets/Settings/` and `ProjectSettings/`. Do not commit them. The launcher restores them when run by the harness (below); building in the Editor GUI does not

### Running in batchmode (real-environment tests and the CLI)

The Editor's Play and the Player can run without windows and without a person touching the Editor. The real-environment tests are in `Unity/` of [tests/RealEnvironment](../../tests/RealEnvironment/README.md); quick checks use [dev/tools/UnityHarness](../tools/UnityHarness/README.md). **Close the Editor before using either** (one project can be open in only one Unity).

## git policy

Only `Assets/` + `ProjectSettings/` + `Packages/` are in git (`Library/` is several GB and is not carried).

Ignore rules are scoped to the [`.gitignore`](.gitignore) in this directory. The root `.gitignore` is for Visual Studio, has no Unity patterns, and **misfires twice**, so these are negated:

- `**/[Pp]ackages/*` (for NuGet) → would catch Unity's `Packages/manifest.json`
- `*.meta` (for Visual Studio's MIDL output) → **would catch Unity's `.meta` files**. A `.meta` holds the asset's GUID; losing it reassigns GUIDs on clone and **breaks every reference in the scene**

The instrumentation package in `artifacts/unity/` is a build output and is not committed (regenerate it with `dotnet dev.cs unity sync`; committing it silently drifts from changes in `src/`).

## Procedures

### Syncing the instrumentation package

```bash
dotnet dev.cs unity sync
```

Run it again after changing the instrumentation runtime in `src/`, `src/UnityCodeGen/`, `src/UnityPackage/` or the rewriter (`src/Transformation`). Changes to game scripts are compiled and instrumented by Unity itself. **Do not run it with the Editor open** (the package's DLLs are locked).

### Rebuilding the scene

The scene and prefabs are generated by a script (`TankSceneBuilder`), which is the source of truth. If they break, use the Editor menu `RTD/Build Tank Scene`, or rebuild in batchmode:

```bash
"C:/Program Files/Unity/Hub/Editor/6000.5.5f1/Editor/Unity.exe" -batchmode -quit -projectPath dev/unity/UnityDebuggee -executeMethod UnityDebuggeeEditor.TankSceneBuilder.BuildTankScene -logFile <log>
```

### Re-checking the dependency DLL assumptions

`UnityDebuggee/Assets/Scripts/RtdPluginLoadCheck.cs` runs automatically through `[RuntimeInitializeOnLoadMethod]` (no GameObject needed). It touches the types for real to check that the dependency DLL closure does not clash with the assemblies shipped with Unity.

1. Start the debugger on port 5700 (no UI needed: `dotnet run --project src/Hosts/App -- --no-ui`; `dotnet dev.cs debugger` also works)
2. Play in Unity → **wait at least 5 seconds** before stopping (the WebSocket check is asynchronous)
3. Search `UnityDebuggee/Logs/Editor.log` for `[RTD]` and check the result

> **Note**: "no error after placing the DLLs" proves nothing. A type clash only becomes an error **once a script references that type**, so this script deliberately touches the candidate types.

### Playing by hand

1. Start the debugger (`dotnet dev.cs debugger`), then open `TankScene` in Unity and Play. WASD moves and turns, Space fires
2. The debugger's Explorer shows a run (`Unity`) → `Assembly-CSharp`
3. Red (patrolling) can be destroyed. Blue (stationary) has no health component in the scene, so in `BlueEnemyTank.TakeHit` nothing after `yield break` runs

- The first time the project is opened, Unity imports it and fetches packages (`Library/` is not in git), which needs the network. Open `TankScene` yourself once; later the Editor reopens the last scene
- `Run In Background` is on (`ProjectSettings.asset`), so the game keeps running while the debugger has focus
- The game scripts are in `Assets/Scripts/` and are instrumented on every compile, so the Map is made on the machine that opens the project

### Known constraints

- Each Play is a new run (domain reload rebuilds the instrumentation runtime). Even in edit mode, running instrumented statements (such as `Shell`'s static field initializers) creates a run, which becomes terminated when Play starts. Playing many times with the debugger open piles up terminated runs
- A WaitPoint stops the main thread. While it is stopped, the Editor cannot be used either
- The Player is instrumented only when opted in (above, "Building the Player"). What IL2CPP changes for the user (type names in expressions, stripped members): [environments.md](../../docs/en/guide/environments.md)「Constraints in Unity」
- Editor tools (`Assets/Editor/` and Editor-only asmdefs) are not instrumented

### Where the assets come from

Nothing in `UnityDebuggee/Assets/` is third-party content.

- The materials, the prefab and the scene are generated by `TankSceneBuilder` from Unity primitives
- `Assets/Settings/` and `ProjectSettings/` are configuration files that Unity writes for a URP project
- The packages in `Packages/manifest.json` are fetched by Unity and are not in this repository

# UnityHarness — a CLI that runs Unity in batchmode

Runs the Unity debuggee (`dev/unity/UnityDebuggee`) without windows. A tool for AI to run quick checks (whether observations arrive, whether it works in the Player) without a person touching the Editor. The launcher is shared with the real-environment tests (`UnityBatch` and `UnityPlayerProcess` in [tests/Harness](../../../tests/Harness/README.md)).

```bash
# Play in the Editor (a PlayMode test in batchmode). 30 seconds by default; connects to the debugger at the product default (ws://localhost:5700/ws)
dotnet run --project dev/tools/UnityHarness -- play --seconds 60

# Build the Player (Windows Standalone, Development. Instrumented by default = RTD_INSTRUMENT_PLAYER)
dotnet run --project dev/tools/UnityHarness -- build-player --backend il2cpp

# Run the built Player without windows
dotnet run --project dev/tools/UnityHarness -- run-player --backend il2cpp --seconds 60
```

| Option | Meaning |
|---|---|
| `--seconds N` | How many seconds to run Play / the Player (default 30) |
| `--url U` | Where the instrumentation runtime connects (default `ws://localhost:5700/ws`. Change it to point to a debugger for tests) |
| `--backend mono\|il2cpp` | The backend of the Player (default mono) |
| `--no-instrument` | Build the Player without instrumentation (to check a Player that has not opted in) |

- Start the debugger separately (`dotnet dev.cs debugger`. If you do not need the UI, `dotnet run --project src/Hosts/App -- --no-ui`). Drive the observation through the Control API (`/api/runs`, `/api/config/observation/sets/...` and `/api/inspect` with `curl`)
- **Close an Editor that has the Unity project open before using it** (only one Unity can open the same project. If it is open, the tool prints the reason and stops)
- The frame rate is fixed at 60 (because with `-nographics` it runs without limit. `Assets/Harness/HarnessFrameRate.cs`)
- The Player is output to `dev/unity/UnityDebuggee/Builds/harness-<backend>/`. Only the most recently built Player can be observed
- The logs are in `artifacts/unity/` (`play.log`, `build-<backend>.log`, `player-<backend>.log`). Settings files that batchmode Unity rewrote (`ProjectSettings/`, `Assets/Settings/`) are restored after it ends to their content just before the start, and the names of the restored files are printed

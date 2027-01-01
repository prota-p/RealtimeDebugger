# tests/Integration — integration tests

The layer that makes processes, WebSocket, DI and real time real, and uses neither a browser nor the host. The meaning of the layers and how to choose one are in [testing.md](../../docs/ja/development/testing.md). Only the practices for writing integration tests are written here.

## Locations and marks

- `<feature>/` (e.g. `Recording/`, `WaitPoint/`). They cross modules, so there is no module level. The integration tests of the UI are placed in the same feature folders
- xUnit fixtures, base classes, collection definitions, and scenarios only for this layer go in `Support/`
- Put `[Trait("Category", "Integration")]` on each class
- The debuggees the tests start (`tests/Debuggees`) are ProjectReferences of this project, so they are built before the tests

## 2 methods

**The real debuggee method** (pins the flow from starting the process through registration to live)

- Inherit `DebuggerIntegrationTestBase` and put on `[Collection(DebuggeeIntegrationCollections.X)]` (A to D). Each collection has its own port for the observation server; inside a collection the tests are serial, and collections run in parallel. Add a class to the lightest collection (even out by time taken)
- Start the debuggee with `DebuggeeLifecycleHelper` in Harness. Harness decides the port to connect to from the running collection and passes it to the debuggee
- Choose the run by process id and the project by name (so as not to pick up the run of another test running in parallel)
- For settings to take effect, wait not for the binding report ("it was sent") but for the applied report (`DebuggerAssertions.WaitForObservationConfigurationAppliedAsync`), then send the input only as many times as needed, and wait for the observation event (such as a hit). Do not keep sending input until it takes effect. Observe the completion of a state transition by waiting for the side that has the state to become idle

**The direct broker operation method** (reproduces timing deterministically, such as registration right after connecting or its crossing with a disconnect)

- The test itself plays the role of the debuggee and operates the `WebSocketMessageBroker` of Protocol directly
- Add a dedicated port per test to `TestPorts` in Harness and use it (do not write a port directly)

Only in the **package route** (`Packaging/`) of the real debuggee method does the test make the debuggee. It makes a throwaway project in a temporary folder outside the repository, installs the instrumentation package packed from the build output from before the tests, builds it, and connects it to the debugger. The debuggees inside the repository are instrumented through project references, so the package's `build/`, `tools/` and `lib/` are exercised only here.

The same folder also installs the debugger tool from its package and starts `rtd` (the other tests start the debugger from the build output)

- The NuGet location is `artifacts/package-smoke/nuget-packages/` (it does not write to the user's cache. Dependencies on nuget.org are fetched only the first time). The logs of pack and build are in the same folder

No test uses the product's default ports (Observation 5700, UI 5710). This layer runs even with the debugger under development left open.

## UI integration tests (bUnit + real DI + real debuggee)

- **Wire it with the same 2 lines as the product** (`AddRealtimeDebugger` + `AddDebuggerUi`). Keep a state where the tests do not know what the UI side registers
- The test gives the environment-dependent implementations (such as `ISourceFileReader`). The test plays the role of the host
- `DebuggerHost` implements only `IAsyncDisposable`, so dispose with `await using var context = new BunitContext();`
- `TestContext` of bUnit collides with that of xUnit v3. Write the xUnit one as `Xunit.TestContext.Current`
- **Wait for rendering with `cut.WaitUntil(…)` (`RenderWaits` in Support)**. `TestTimeouts` in Harness decides the limit
- **While watching a display that decays (heat, the waited mark), keep sending commands** (`DebuggeeLifecycleHelper.SendCommandsUntilCancelledAsync`). The test debuggees stop without input and the display disappears in about 1 second, so keep sending to make "the display is shown" a fact that is bound to hold sooner or later. If you look for an element in another render after the wait for the display ends, it can cool down in between, so choose the element to use inside the render you are waiting for
- **Click with `BunitClicks.ClickAsync`** (Fixtures); do not write `Find(...).Click()` directly. While live ticks cause redraws, a redraw between finding and clicking reassigns the event handler id, and the click does not reach the handler. `ClickAsync` does the finding and the click within 1 turn of the renderer's dispatcher. `await` waits until the handler completes, so right after it you may assert "did it take effect" directly

## Asserting on time (only when the orders of magnitude are apart)

- **Lower side** (avoid flakiness): multiply the measured value of the normal case by a margin of several times or more that allows for the variation of the execution environment
- **Upper side** (guarantee detection): make it smaller than the minimum of the timeout paths taken on a regression. If the product side has a timeout safeguard (an explicit limit), the reference for the upper side is **the value of the safeguard**, not the default (a regression caught by the safeguard "succeeds" faster than the default)
- Leave the basis of the threshold (measured value, the timeout setting referred to) in a comment in the test

## During a run

- For a test that runs longer than 10 seconds, a long-running warning appears in the run log (`xunit.runner.json`). When it appears, determine "a problem of the test or the behavior of the product" and record it
- The debugger's log and the debuggee's output are printed only for a failed test (for how it works, see [the Harness README](../Harness/README.md)). To let them stream all the time, `REALTIMEDEBUGGER_TEST_ECHO=1`
- To keep the artifacts an E2E test wrote (the files of the session and Recordings), set `RTD_KEEP_E2E_ROOT`. To check their form, the agent itself reads them

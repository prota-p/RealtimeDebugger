# tests/Browser — browser tests

The layer that makes real the assembly of the host (`DebuggerApp`. In the test process), Blazor Server and the renderer of a headless browser, and uses no OS windows. The meaning of the layers and how to choose one are in [testing.md](../../docs/ja/development/testing.md). Only the practices for writing browser tests are written here.

## How to run

- They run every time in a normal test run (`dotnet dev.cs test`) (not with `--unit`). For only this project, `dotnet run --project tests/Browser/RealtimeDebugger.Tests.Browser.csproj`
- **Without a browser they are skipped** (not failed). The search order is the environment variable `RTD_BROWSER` (the path of the executable) → Chrome / Chromium (the default locations on Windows, the app on macOS, `google-chrome` / `chromium` on PATH). Edge is not chosen automatically (even with a throwaway profile it signs in implicitly with the Windows account and starts syncing. To use it, name it with `RTD_BROWSER`)
- No window appears (`--headless=new`), so they do not take the focus and run even with the debugger under development left open (they do not use the product's default port)
- The host (`src/Hosts/App`) and the debuggees are ProjectReferences of this project, so they are built before the tests. A target in the csproj copies the manifest of the host's static assets (`RealtimeDebugger.staticwebassets.*.json`) to the test output

## How it works

- **One browser per collection, one host and one tab per test**. The collection fixture (`Support/BrowserDebuggerHost`) has the headless browser, and a test starts a host and opens a tab with `host.StartAsync()` and closes them with `await using`
- The host is started anew for each test so that observation state is not carried over (ended runs remain in SCOPE, and settings and Recordings pile up in `.rtd`). The location of `.rtd` is a temporary directory given with `--root`; the settings files and Recordings start empty and disappear at the end of the test
- Ports are per collection (`DebuggeeIntegrationCollections` in Harness. Observation, UI, CDP). Inside a collection the tests run serially, and collections run in parallel
- 2 collections: `Browser` (`LiveBrowserDebuggerHost`. The real observation stack; debuggees are connected with `DebuggeeLifecycleHelper` in Harness) and `BrowserStub` (`StubBrowserDebuggerHost`. Replaces the store `IObservationState` and the request adapter `IDebuggerRequests` with the fakes in Fixtures through DI, and has the data chosen by the test drawn). Hosts with different compositions go in separate collections
- The host's log flows to the diagnostics buffer of the collection and is printed only for a failed test ([the Harness README](../Harness/README.md)). JS failures on the browser side also appear there as `Browser exception` / `Browser console`

## How to write

- At the head of each test, `host.RequireBrowser()` (`Assert.Skip` without a browser)
- Tests that only send HTTP to the assembled host (the safeguards of the UI port. `UiPortGuardTests`, `UiPortFetchSiteGuardTests`) and other tests of the host that use no browser are placed in `Host/` (only this layer can reference the host). They do not call `RequireBrowser`. Each test of the UI port starts the host itself on a dedicated port (`UiPortGuardHost`. Its collection only makes the classes serial)
- The targets are **only the layers that cannot be seen in unit and integration tests** (real rendering, real clicks, dimensions, layout). Do not bring checks of the meaning of the DOM (values of `data-*`) here
- What you touch is `CdpClient` (Harness). A click goes to the real coordinates of the element's center (`ClickAsync`), and does not reach it if it is covered (it says where it reached and fails). It checks that the click reached the element, and when a redraw between press and release made it reach the parent, it presses again. If the parent has its own click handler, that operation happens once before the second press, so a test whose click target has a parent with an on / off toggle checks the result by state. Wait for reads with `WaitForAsync`
  - Do not add Playwright. Headless Chromium speaks the same CDP, so `CdpClient` (only the BCL) is enough, and there is no trouble with waiting thanks to `TestWait`. The advantages of Playwright (automatic waiting, WebKit) are not worth the price of downloading browsers and of the dependency
- **A virtualized list (`VirtualizedList`) sometimes lays itself out again right after opening**. Right after it is made, the drawn range shifts by one row and then comes back, and row components are reused by position, so the measured element changes to the content of another row before the press. `ClickAsync` judges whether it reached by the element the selector points to at the time of the click, so if the same row has come to the same position it counts as reached, and if it hits the neighboring row it fails (add no wait)
- To see layouts of different widths, change the viewport of one tab with `CdpClient.SetViewportAsync(width, height)` (the default window is 1400x900). `CaptureScreenshotAsync` removes the viewport override after capturing
- Call the Control API by passing `session.ObservationPort` to `AppControlApi` (Harness). To send input to the debuggee after placing settings, first wait for the applied report with `AppControlApi.WaitForObservationConfigurationAppliedAsync`, and then send only as many times as needed

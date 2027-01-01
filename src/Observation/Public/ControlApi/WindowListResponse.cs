using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/windows`. Material for building the `Window Selector` of a `window` target of `Screenshot`.</summary>
/// <remarks>
/// Not an observation fact but the current top-level windows, queried from the OS on the spot (they change the next moment).
/// The same list the UI input field reads; this endpoint exists so that there is no "operation possible only from the UI".
/// In an environment that cannot capture, the list of windows is empty and <paramref name="Capture"/> gives the reason (so that it is not read as "there are no windows").
/// </remarks>
/// <param name="Windows">Current top-level windows. Empty in an environment that cannot capture.</param>
/// <param name="Capture">Whether this debugger can capture the screen (an environment that cannot capture, no output location, capture stopped).</param>
[Governance.ExternalShape]
public sealed record WindowListResponse(IReadOnlyList<TopLevelWindow> Windows, ScreenshotCaptureAvailability Capture);

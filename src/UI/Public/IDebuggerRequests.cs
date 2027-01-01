using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.UI.Public;

/// <summary>
/// Contract of what the UI requests of `DebuggerHost` (the Commands Inspect / Freeze, and configuration edits to the Observation Configuration per row or `Screenshot`).
/// </summary>
/// <remarks>
/// Mirrors the `DebuggerHost` contract as an interface on the UI side; the implementation is limited to one class, the Request Adapter (`Requests/`)
/// (module-structure.md「UI（デバッガ UI）」). Method names distinguish Commands from configuration edits.
/// A response is not a fact (Inspect is a live evaluation; item 4 of ui-internals.md「設計原則（骨格）」. An accepted configuration change returns as a fact through an event of DebuggerHost.
/// The response to Freeze is the id of the created Recording, and the list returns as a fact when the store reads it again), so keep it in the local state of the caller (pane) and do not put it into the store.
/// </remarks>
public interface IDebuggerRequests
{
    /// <summary>Evaluates an expression once against the Trace Values already captured by the latest TraceHit (Inspect). A resolution failure is returned in the Status of the response, not as an exception.</summary>
    /// <param name="extent">How much of the value to copy (Trace Value Extent). null and omitted numbers mean the Inspect defaults.</param>
    Task<InspectResponse> InspectAsync(Guid runId, Guid buildId, int statementId, string expression, TraceValueExtent? extent = null, CancellationToken cancellationToken = default);

    /// <summary>Materializes the window of the Flight Recorder as a Recording (Freeze; a copy, not a stop). null if there is no output destination.</summary>
    Task<FreezeResult?> FreezeAsync(string? note = null, CancellationToken cancellationToken = default);

    /// <summary>Requests that the debugger itself stop (closing the browser tab leaves the debugger running, so this is the entry for stopping it from the screen). false if the host has no way to stop.</summary>
    /// <remarks>AI requests the same thing with `POST /api/shutdown` of the Control API (never create an operation that only the UI can do).</remarks>
    bool RequestShutdown();

    // Configuration edits (per Observation Set Row or `Screenshot`; idempotent operations on the Observation Configuration). The Acceptance Result is returned synchronously, and an accepted change returns as a fact through an event of DebuggerHost.
    // Whole replacement of a set is not exposed in the UI (editing a whole configuration belongs to AI and to manual editing while stopped).

    /// <summary>Creates an empty Observation Set. `DebuggerHost` makes the id from the name.</summary>
    Task<ObservationConfigurationAcceptance> CreateSetAsync(string name, CancellationToken cancellationToken = default);

    Task<ObservationConfigurationAcceptance> RenameSetAsync(string setId, string name, CancellationToken cancellationToken = default);

    /// <summary>Changes the note of a set (removes it if empty).</summary>
    Task<ObservationConfigurationAcceptance> SetSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default);

    /// <summary>Switches the current set (only the rows of the current set are active).</summary>
    Task<ObservationConfigurationAcceptance> SetCurrentSetAsync(string setId, CancellationToken cancellationToken = default);

    /// <summary>Removes a set along with its rows.</summary>
    Task<ObservationConfigurationAcceptance> RemoveSetAsync(string setId, CancellationToken cancellationToken = default);

    /// <summary>Rewrites a row in the form of deciding the next row from the current row (no other operation gets in between reading and writing). <c>RowEdits</c> holds the rules.</summary>
    /// <param name="update">Returns the next row from the current row (null if there is none). Returning null removes the row.</param>
    Task<ObservationConfigurationAcceptance> UpdateObservationSetRowAsync(string setId, string projectStableKey, int statementId, Func<ObservationSetRow?, ObservationSetRow?> update, CancellationToken cancellationToken = default);

    /// <summary>Places a `Screenshot` (replaces it if the project has one). The outcome returns in the per-run `Screenshot Coverage`, not in the Binding Report.</summary>
    Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default);

    Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default);

    /// <summary>List of the top-level windows that exist now (the candidates shown by the `Window Selector` input).</summary>
    /// <remarks>
    /// Not Execution Facts but a query to the OS on the spot, so it is placed here rather than in the store (keep the response local to the caller).
    /// AI reads the same list with `GET /api/windows` of the Control API (never create an operation that only the UI can do).
    /// </remarks>
    IReadOnlyList<TopLevelWindow> ListWindows();

    /// <summary>Captures just one image of a candidate for the target of a `Screenshot` (the preview in the dialog for choosing the target).</summary>
    /// <remarks>Like the list, a query to the OS on the spot; keep the image local to the caller (do not put it into the store). <see cref="OperationCanceledException"/> if canceled.</remarks>
    Task<ScreenshotPreview> PreviewScreenshotAsync(ScreenshotTarget target, CancellationToken cancellationToken = default);
}

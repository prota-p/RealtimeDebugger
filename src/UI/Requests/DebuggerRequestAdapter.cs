using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.UI.Requests;

/// <summary>
/// Request Adapter. Relays <see cref="IDebuggerRequests"/> (Command + configuration edits per row or `Screenshot`) to the <c>DebuggerHost</c> contract in one line.
/// Only two places in the UI touch <c>DebuggerHost</c>: the entrance for facts (<c>SharedObservationState</c>) and this class, the exit for requests (rule <c>Arch.Ui.DebuggerHostIsTouchedOnlyByStoreAndRequests</c>).
/// </summary>
/// <remarks>Makes no decisions (the vocabulary is the same, so there is no conversion either).</remarks>
internal sealed class DebuggerRequestAdapter(DebuggerHost debuggerHost) : IDebuggerRequests
{
    public Task<InspectResponse> InspectAsync(Guid runId, Guid buildId, int statementId, string expression, TraceValueExtent? extent = null, CancellationToken cancellationToken = default)
        => debuggerHost.InspectTraceValueAsync(runId, buildId, statementId, expression, extent, cancellationToken: cancellationToken);

    public Task<FreezeResult?> FreezeAsync(string? note = null, CancellationToken cancellationToken = default)
        => debuggerHost.FreezeAsync(note, cancellationToken);

    public bool RequestShutdown() => debuggerHost.RequestShutdown();

    public Task<ObservationConfigurationAcceptance> CreateSetAsync(string name, CancellationToken cancellationToken = default)
        => debuggerHost.CreateObservationSetAsync(name, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RenameSetAsync(string setId, string name, CancellationToken cancellationToken = default)
        => debuggerHost.RenameObservationSetAsync(setId, name, cancellationToken);

    public Task<ObservationConfigurationAcceptance> SetSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default)
        => debuggerHost.SetObservationSetNoteAsync(setId, note, cancellationToken);

    public Task<ObservationConfigurationAcceptance> SetCurrentSetAsync(string setId, CancellationToken cancellationToken = default)
        => debuggerHost.SetCurrentObservationSetAsync(setId, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RemoveSetAsync(string setId, CancellationToken cancellationToken = default)
        => debuggerHost.RemoveObservationSetAsync(setId, cancellationToken);

    public Task<ObservationConfigurationAcceptance> UpdateObservationSetRowAsync(string setId, string projectStableKey, int statementId, Func<ObservationSetRow?, ObservationSetRow?> update, CancellationToken cancellationToken = default)
        => debuggerHost.UpdateObservationSetRowAsync(setId, projectStableKey, statementId, update, cancellationToken);

    public Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default)
        => debuggerHost.PutScreenshotAsync(entry, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default)
        => debuggerHost.RemoveScreenshotAsync(projectStableKey, cancellationToken);

    public IReadOnlyList<TopLevelWindow> ListWindows() => debuggerHost.ListWindows();

    public Task<ScreenshotPreview> PreviewScreenshotAsync(ScreenshotTarget target, CancellationToken cancellationToken = default)
        => debuggerHost.PreviewScreenshotAsync(target, cancellationToken);
}

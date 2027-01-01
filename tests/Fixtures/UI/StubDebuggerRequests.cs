using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.Tests.Fixtures.UI;

/// <summary>
/// The stand-in for the exit of requests. <see cref="Handler"/> creates the responses of Inspect, and the calls are kept in <see cref="Calls"/>. <see cref="Pending"/> creates an incomplete response.
/// Configuration edits are kept in <see cref="ObservationConfigurationCalls"/>, and <see cref="ObservationConfigurationHandler"/> creates the acceptance results (accepted, without bindings, by default).
/// A row update is applied to <see cref="Rows"/> (the current rows), and the result is written back when accepted.
/// </summary>
internal sealed class StubDebuggerRequests : IDebuggerRequests
{
    /// <param name="Extent">The extent that was sent (null if omitted).</param>
    public sealed record Call(Guid RunId, Guid BuildId, int StatementId, string Expression, TraceValueExtent? Extent = null);

    /// <summary>One configuration edit.</summary>
    /// <param name="Row">The result of the row update (null if removed). null for other operations.</param>
    /// <param name="Screenshot">The entry when a `Screenshot` was placed.</param>

    /// <param name="Name">The name when creating or renaming a set (when creating, the id is not decided yet, so SetId is empty).</param>
    /// <param name="Note">The value when the note of a set was changed (null if removed).</param>
    public sealed record ObservationConfigurationCall(
        ObservationConfigurationOperation Operation,
        string SetId,
        string? ProjectStableKey = null,
        int? StatementId = null,
        ObservationSetRow? Row = null,
        ScreenshotEntry? Screenshot = null,
        string? Name = null,
        string? Note = null);

    public enum ObservationConfigurationOperation
    {
        UpdateRow,
        PutScreenshot,
        RemoveScreenshot,
        CreateSet,
        RenameSet,
        SetSetNote,
        SetCurrentSet,
        RemoveSet,
    }

    /// <summary>The current rows (set, project, statement → row). The test places them first, and accepted updates are written back.</summary>
    public Dictionary<(string SetId, string ProjectStableKey, int StatementId), ObservationSetRow> Rows { get; } = [];

    public List<Call> Calls { get; } = [];

    public List<ObservationConfigurationCall> ObservationConfigurationCalls { get; } = [];

    /// <summary>Expression → response. The default is Success without children.</summary>
    public Func<Call, Task<InspectResponse>> Handler { get; set; } = call => Task.FromResult(Success(call, []));

    /// <summary>Configuration edit → acceptance result. The default is accepted (Revision is always 1).</summary>
    public Func<ObservationConfigurationCall, Task<ObservationConfigurationAcceptance>> ObservationConfigurationHandler { get; set; } = _ => Task.FromResult(ObservationConfigurationAcceptance.Accepted(1, []));

    /// <summary>Keeps the notes of Freeze (including null) in order.</summary>
    public List<string?> FreezeCalls { get; } = [];

    /// <summary>Freeze → result. The default pretends that one empty Recording was created.</summary>
    public Func<string?, Task<FreezeResult?>> FreezeHandler { get; set; } =
        note => Task.FromResult<FreezeResult?>(new FreezeResult(@"C:\repo\.rtd\recordings\2026-09-09_120000", new RecordingSummary("2026-09-09_120000", DateTimeOffset.UnixEpoch, note, [])));

    public Task<InspectResponse> InspectAsync(Guid runId, Guid buildId, int statementId, string expression, TraceValueExtent? extent = null, CancellationToken cancellationToken = default)
    {
        var call = new Call(runId, buildId, statementId, expression, extent);
        Calls.Add(call);
        return Handler(call);
    }

    public Task<FreezeResult?> FreezeAsync(string? note = null, CancellationToken cancellationToken = default)
    {
        FreezeCalls.Add(note);
        return FreezeHandler(note);
    }

    /// <summary>The number of times a shutdown was requested.</summary>
    public int ShutdownCalls { get; private set; }

    /// <summary>Whether the host has a way to shut down (it does by default).</summary>
    public bool AcceptsShutdown { get; set; } = true;

    public bool RequestShutdown()
    {
        ShutdownCalls++;
        return AcceptsShutdown;
    }

    public async Task<ObservationConfigurationAcceptance> UpdateObservationSetRowAsync(string setId, string projectStableKey, int statementId, Func<ObservationSetRow?, ObservationSetRow?> update, CancellationToken cancellationToken = default)
    {
        var key = (setId, projectStableKey, statementId);
        var next = update(Rows.GetValueOrDefault(key));
        var acceptance = await Record(new ObservationConfigurationCall(ObservationConfigurationOperation.UpdateRow, setId, projectStableKey, statementId, Row: next));
        if (acceptance.IsAccepted)
        {
            if (next is null)
            {
                Rows.Remove(key);
            }
            else
            {
                Rows[key] = next;
            }
        }

        return acceptance;
    }

    public Task<ObservationConfigurationAcceptance> CreateSetAsync(string name, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.CreateSet, string.Empty, Name: name));

    public Task<ObservationConfigurationAcceptance> RenameSetAsync(string setId, string name, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.RenameSet, setId, Name: name));

    public Task<ObservationConfigurationAcceptance> SetSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.SetSetNote, setId, Note: note));

    public Task<ObservationConfigurationAcceptance> SetCurrentSetAsync(string setId, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.SetCurrentSet, setId));

    /// <summary>When accepted, also removes the rows of the set from <see cref="Rows"/> (the set disappears together with its rows).</summary>
    public async Task<ObservationConfigurationAcceptance> RemoveSetAsync(string setId, CancellationToken cancellationToken = default)
    {
        var acceptance = await Record(new ObservationConfigurationCall(ObservationConfigurationOperation.RemoveSet, setId));
        if (acceptance.IsAccepted)
        {
            foreach (var key in Rows.Keys.Where(key => key.SetId == setId).ToList())
            {
                Rows.Remove(key);
            }
        }

        return acceptance;
    }

    public Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.PutScreenshot, string.Empty, entry.ProjectStableKey, Screenshot: entry));

    public Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default)
        => Record(new ObservationConfigurationCall(ObservationConfigurationOperation.RemoveScreenshot, string.Empty, projectStableKey));

    /// <summary>The window candidates. Empty by default (the same as an environment without a port for how to capture).</summary>
    public List<TopLevelWindow> Windows { get; } = [];

    public IReadOnlyList<TopLevelWindow> ListWindows()
    {
        ListWindowsCount++;
        return Windows;
    }

    /// <summary>How many times the window list was fetched (to check that it is not fetched on every render).</summary>
    public int ListWindowsCount { get; private set; }

    /// <summary>The candidates for which a preview was requested (in order).</summary>
    public List<ScreenshotTarget> PreviewCalls { get; } = [];

    /// <summary>The answer of a preview. The default is a 1x1 picture titled with the kind of the candidate. To hold back the answer (for checking concurrency), return a Task that does not complete.</summary>
    public Func<ScreenshotTarget, Task<ScreenshotPreview>> Preview { get; set; } =
        target => Task.FromResult(new ScreenshotPreview(ScreenshotPreviewStatus.Captured, $"{target.Kind} {target.Window?.TitleContains}".TrimEnd(), 1, 1, new byte[] { 0xFF, 0xD8 }));

    public Task<ScreenshotPreview> PreviewScreenshotAsync(ScreenshotTarget target, CancellationToken cancellationToken = default)
    {
        PreviewCalls.Add(target);
        return Preview(target);
    }

    private Task<ObservationConfigurationAcceptance> Record(ObservationConfigurationCall call)
    {
        ObservationConfigurationCalls.Add(call);
        return ObservationConfigurationHandler(call);
    }

    public static InspectResponse Success(Call call, IReadOnlyList<VariableNode> children) =>
        new("r", call.RunId, call.BuildId, ProjectStableKey: null, call.StatementId, call.Expression, InspectResponseStatus.Success, null, string.Empty,
            new VariableNode(call.Expression, "T", "{" + call.Expression + "}", VariableKind.Object, children));

    public static InspectResponse Status(Call call, InspectResponseStatus status, string errorSummary = "") =>
        new("r", call.RunId, call.BuildId, ProjectStableKey: null, call.StatementId, call.Expression, status, null, errorSummary, null);

    /// <summary>A response that does not complete (to check the display while sending and the suppression of duplicate sends).</summary>
    public static TaskCompletionSource<InspectResponse> Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

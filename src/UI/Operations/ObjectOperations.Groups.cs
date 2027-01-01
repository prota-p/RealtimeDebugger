using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations;

/// <summary>Execution of operations on groups (Observation Set, `Screenshot`) and places (project, file, method).</summary>
/// <remarks>
/// A request to a group waits for the reply per target, not per row (<see cref="IsPending(OperationTarget)"/>). If it did not get through, the notice bar of the requesting pane says so, as with statements.
/// The dialog for choosing the target of a `Screenshot` is also held here (it can be opened from Explorer even when the Observation Sets pane is collapsed).
/// </remarks>
internal sealed partial class ObjectOperations
{
    private readonly HashSet<OperationTarget> _pendingTargets = [];

    /// <summary>Whether a reply to a request to this group (Observation Set, `Screenshot`) is pending.</summary>
    public bool IsPending(OperationTarget target) => _pendingTargets.Contains(target);

    /// <summary>
    /// Opens the dialog for choosing the target of a `Screenshot` (if the project has one, edits it starting from the current target; if not, adds starting from `process`).
    /// The `+` of the Observation Sets pane, clicking a `Screenshot` row, `Target…` in the menu, and `Add screenshot…` in Explorer all go through here.
    /// If a request did not get through, the notice bar of the pane that opened the dialog (<paramref name="origin"/>) says so (a dialog does not hold the clicked position).
    /// </summary>
    public void OpenScreenshot(string projectStableKey, RequestOrigin origin) =>
        Show(new ScreenshotSurface(
            new ScreenshotOperationTarget(projectStableKey),
            store.ObservationConfiguration.Snapshot.Accepted.Screenshots.GetValueOrDefault(projectStableKey),
            ListWindows(),
            origin));

    /// <summary>
    /// Requests with the target chosen in the dialog. Replaces the project's `Screenshot` (when editing, the note and the size carry over; fields the UI does not edit are never silently removed).
    /// If the target is the same as now, closes without requesting. Closes if accepted, stays open if rejected (the notice bar states the reason).
    /// </summary>
    public async Task ApplyScreenshotAsync(ScreenshotTargetDraft draft)
    {
        if (Surface is not ScreenshotSurface dialog)
        {
            return;
        }

        if (dialog.Existing is { } existing && IsSameTarget(existing, draft))
        {
            Close();
            return;
        }

        var entry = new ScreenshotEntry(
            dialog.Screenshot.ProjectStableKey,
            draft.Target,
            draft.Target == ScreenshotTargetKind.Window ? new WindowSelector(draft.TitleContains!, draft.ProcessName) : null,
            dialog.Existing?.Note,
            dialog.Existing?.LongEdge);
        if (await RequestAsync(dialog.Origin, dialog.Screenshot, () => requests.PutScreenshotAsync(entry), next: dialog) && ReferenceEquals(Surface, dialog))
        {
            Close();
        }
    }

    /// <summary>
    /// `Use` with `none` (do not capture) chosen in the dialog: if the project has a `Screenshot`, removes it (the same request as `Remove` in the menu); if not, closes without requesting.
    /// Closes once requested (removing is not confirmed; it can be restored right away in the same form).
    /// </summary>
    public Task ApplyNoScreenshotAsync()
    {
        if (Surface is not ScreenshotSurface dialog)
        {
            return Task.CompletedTask;
        }

        if (dialog.Existing is null)
        {
            Close();
            return Task.CompletedTask;
        }

        return RunOnScreenshotAsync(dialog.Screenshot, OperationKind.RemoveScreenshot, dialog.Origin);
    }

    /// <summary>Captures one image of the candidate in the dialog. For `process`, captures that process if the focused run has the project; otherwise null (there is nothing to capture).</summary>
    public Task<ScreenshotPreview?> PreviewScreenshotAsync(ScreenshotTargetDraft draft, CancellationToken cancellationToken)
    {
        ScreenshotTarget? target = draft.Target switch
        {
            ScreenshotTargetKind.Window => ScreenshotTarget.OfWindow(new WindowSelector(draft.TitleContains!, draft.ProcessName)),
            ScreenshotTargetKind.Desktop => ScreenshotTarget.Desktop,
            _ => FocusedProcessIdOf((Surface as ScreenshotSurface)?.Screenshot.ProjectStableKey) is { } processId ? ScreenshotTarget.Process(processId) : null,
        };
        return target is null ? Task.FromResult<ScreenshotPreview?>(null) : PreviewOfAsync(target, cancellationToken);
    }

    private Task RunOnSetAsync(ObservationSetOperationTarget target, OperationKind kind, RequestOrigin origin, double x, double y)
    {
        var accepted = store.ObservationConfiguration.Snapshot.Accepted;
        if (!accepted.Sets.TryGetValue(target.SetId, out var set))
        {
            Close();
            return Task.CompletedTask;
        }

        switch (kind)
        {
            case OperationKind.SwitchToSet:
                // Not confirmed (the waits of the current set are released; the hover says so). If it is the current set, only close.
                if (string.Equals(accepted.CurrentSetId, set.Id, StringComparison.Ordinal))
                {
                    Close();
                    return Task.CompletedTask;
                }

                return RequestAsync(origin, target, () => requests.SetCurrentSetAsync(set.Id));

            case OperationKind.RenameSet:
            case OperationKind.EditSetNote:
                // Existing text is edited in place if it is shown where the menu was opened (the heading). If it is not shown there, a nearby popover (the `▾` menu).
                if ((Surface as MenuSurface)?.EditInPlace is { } editInPlace)
                {
                    Close();
                    if (editInPlace(target, kind))
                    {
                        return Task.CompletedTask;
                    }
                }

                Show(new TextSurface(target, kind, kind == OperationKind.RenameSet ? set.Name : set.Note ?? string.Empty, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.DeleteSet when set.Rows.Count > 0:
                // `.rtd/config/` is ignored in the user's repository and cannot be restored, so a set that has rows is confirmed.
                Show(new ConfirmSurface(target, kind, set.Rows.Count, set.Name, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.DeleteSet:
                return RequestAsync(origin, target, () => requests.RemoveSetAsync(set.Id));

            default:
                Close();
                return Task.CompletedTask;
        }
    }

    // Commit of the add/edit popover (name and note of a set). No request if unchanged. An empty name cancels; an empty note removes the note.
    private Task CommitSetTextAsync(ObservationSetOperationTarget target, OperationKind kind, RequestOrigin origin, string value)
    {
        if (!store.ObservationConfiguration.Snapshot.Accepted.Sets.TryGetValue(target.SetId, out var set))
        {
            Close();
            return Task.CompletedTask;
        }

        if (kind == OperationKind.RenameSet)
        {
            if (value.Length == 0 || string.Equals(value, set.Name, StringComparison.Ordinal))
            {
                Close();
                return Task.CompletedTask;
            }

            return RequestAsync(origin, target, () => requests.RenameSetAsync(set.Id, value));
        }

        if (string.Equals(value, set.Note ?? string.Empty, StringComparison.Ordinal))
        {
            Close();
            return Task.CompletedTask;
        }

        return RequestAsync(origin, target, () => requests.SetSetNoteAsync(set.Id, value.Length == 0 ? null : value));
    }

    // Removing a `Screenshot` is not confirmed (one per project, and it can be restored right away in the same form).
    private Task RunOnScreenshotAsync(ScreenshotOperationTarget target, OperationKind kind, RequestOrigin origin)
    {
        switch (kind)
        {
            case OperationKind.ScreenshotTarget:
                OpenScreenshot(target.ProjectStableKey, origin);
                return Task.CompletedTask;

            case OperationKind.RemoveScreenshot:
                return RequestAsync(origin, target, () => requests.RemoveScreenshotAsync(target.ProjectStableKey));

            default:
                Close();
                return Task.CompletedTask;
        }
    }

    private Task RunOnPlaceAsync(PlaceOperationTarget target, OperationKind kind, RequestOrigin origin)
    {
        switch (kind, target)
        {
            case (OperationKind.FilterTraceLogHere, _):
                Close();
                // Move the Focus whether or not there is a listener (Trace Log) (if placed in the argument of ?.Invoke, it is not evaluated when there is no listener).
                var depth = SelectPlace(target);
                TraceLogNarrowRequested?.Invoke(depth);
                return Task.CompletedTask;

            case (OperationKind.AddScreenshot, ProjectPlaceOperationTarget { ProjectStableKey: { Length: > 0 } key }):
                OpenScreenshot(key, origin);
                return Task.CompletedTask;

            case (OperationKind.CopyPath, ProjectPlaceOperationTarget project):
                Close();
                return CopyAsync(project.Path);

            case (OperationKind.CopyPath, FilePlaceOperationTarget file):
                Close();
                return CopyAsync(file.Path);

            case (OperationKind.CopyName, MethodPlaceOperationTarget method):
                Close();
                return CopyAsync(method.Name);

            default:
                Close();
                return Task.CompletedTask;
        }
    }

    // Makes the place the Focus and returns the depth for narrowing Trace Log (the same entry as `Filter Trace Log here` of a statement).
    private TraceLogPlaceDepth SelectPlace(PlaceOperationTarget target)
    {
        switch (target)
        {
            case FilePlaceOperationTarget file:
                focus.SelectFile(file.RunId, file.BuildId, file.FileIndex);
                return TraceLogPlaceDepth.File;
            case MethodPlaceOperationTarget method:
                focus.SelectMethod(method.RunId, method.BuildId, method.FileIndex, method.MethodIndex);
                return TraceLogPlaceDepth.Method;
            default:
                focus.SelectProject(target.RunId, target.BuildId);
                return TraceLogPlaceDepth.Project;
        }
    }

    // Requests to a group. Closes the popover once requested (replaces it with the follow-up popover if there is one). If it did not get through, the notice bar of the requesting pane says so. No repeated request until the reply returns.
    // Returns whether it was accepted (false also when it did not get through).
    private async Task<bool> RequestAsync(RequestOrigin origin, OperationTarget target, Func<Task<ObservationConfigurationAcceptance>> request, OperationSurface? next = null)
    {
        if (!_pendingTargets.Add(target))
        {
            Show(next);
            return false;
        }

        problems.Clear(origin);
        Surface = next;
        Changed?.Invoke();
        try
        {
            var accepted = (await request()).IsAccepted;
            _pendingTargets.Remove(target);
            Changed?.Invoke();
            return accepted;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Operation request failed: Target={Target}", target);
            _pendingTargets.Remove(target);
            problems.Report(origin, RequestProblem.RequestFailed);
            Changed?.Invoke();
            return false;
        }
    }

    // Window candidates. Not Execution Facts but a query to the OS on the spot, so they are fetched only when the dialog is opened (not on every draw).
    private IReadOnlyList<TopLevelWindow> ListWindows()
    {
        try
        {
            return requests.ListWindows();
        }
        catch (Exception ex)
        {
            // Only choosing a window is impossible; typing a fragment of the title or choosing another kind is still possible.
            logger.LogWarning(ex, "Listing top-level windows failed.");
            return [];
        }
    }

    // An exception from a failed capture is logged, and only "cannot capture" is returned to the dialog (the preview is an aid for deciding and does not block deciding).
    private async Task<ScreenshotPreview?> PreviewOfAsync(ScreenshotTarget target, CancellationToken cancellationToken)
    {
        try
        {
            return await requests.PreviewScreenshotAsync(target, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Screenshot preview failed: Kind={Kind}", target.Kind);
            return ScreenshotPreview.Failed(ScreenshotPreviewStatus.Unavailable);
        }
    }

    // The process id of the focused run if it has the project (what the `process` target captures).
    private int? FocusedProcessIdOf(string? projectStableKey) =>
        focus.RunId is { } runId
        && FocusRuns.Of(store, focus).FindRun(runId) is { ProcessId: > 0 } run
        && run.Projects.Any(project => string.Equals(project.InstrumentationMap.ProjectStableKey, projectStableKey, StringComparison.Ordinal))
            ? run.ProcessId
            : null;

    private static bool IsSameTarget(ScreenshotEntry entry, ScreenshotTargetDraft draft) =>
        draft.Target == entry.Target
        && (draft.Target != ScreenshotTargetKind.Window
            || (string.Equals(draft.TitleContains, entry.Window?.TitleContains, StringComparison.Ordinal)
                && string.Equals(draft.ProcessName, entry.Window?.ProcessName, StringComparison.Ordinal)));
}

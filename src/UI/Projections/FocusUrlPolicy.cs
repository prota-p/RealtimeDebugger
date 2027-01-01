using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Converts between the Focus and the URL (<see cref="FocusLink"/>) (ui/overview.md「関心と URL」). The URL is a copy of the Focus, not a store.
/// <see cref="FocusLink"/> holds the form of the URL (format, parsing); this holds the pure functions for copying from the Focus (<see cref="Of"/>) and resolving in the read source (<see cref="Resolve"/>).
/// "When it is evaluated and who writes" belongs to the invisible pane (<c>FocusUrlPolicyPane</c>).
/// </summary>
internal static class FocusUrlPolicy
{
    /// <summary>Copies the current Focus (written to the URL with <see cref="FocusSnapshot.ToLink"/>). Has no recording in LIVE. Has a tick only when pinned (the latest has no value to fix in the URL. Regardless of the read source).</summary>
    public static FocusSnapshot Of(FocusState focus) =>
        new(
            focus.Mode == FocusMode.Recording ? focus.RecordingId : null,
            focus.RunId,
            focus.BuildId,
            focus.FileIndex,
            focus.MethodIndex,
            focus.StatementId,
            focus.TickSeq)
        {
            ExecutionNodeId = focus.ExecutionNodeId,
            HitSeq = focus.HitSeq,
            ProjectStableKey = focus.ProjectStableKey,
            FileRelativePath = focus.FileRelativePath,
        };

    /// <summary>
    /// A copy of the current Focus without the time position (tick, and hit, which is a position within the tick) and the names of the place. What one-time notices (the part that could not be opened, unpinned)
    /// compare against for "has the Focus moved from there" (a seek does not clear them. The names are a redundant copy of the identity, so the place has not moved even if they are set later).
    /// </summary>
    public static FocusSnapshot PlaceOf(FocusState focus) => Of(focus) with { TickSeq = null, HitSeq = null, ProjectStableKey = null, FileRelativePath = null };

    /// <summary>
    /// Resolves the components in the read source (live, or the snapshot of an Opened Recording) in order from the outside, and drops everything inward from the first one that cannot be resolved.
    /// The caller resolves the recording (whether it can be opened) beforehand (here, <paramref name="source"/> is the answer). The tick is kept only when the run was resolved.
    /// </summary>
    /// <remarks>
    /// Fitting the tick to the readable range is the job of the Seek Policy. Only a tick for which LIVE cannot make a snapshot (outside the window, the run has ended) is dropped here
    /// (instead of saying "unpinned" right after opening, it is reported as the part that could not be opened).
    /// </remarks>
    public static FocusSnapshot Resolve(FocusLink link, IObservationRuns source) =>
        ResolveNodeAndHit(link, ResolvePlace(link, source), source);

    /// <summary>
    /// Resolves the node and hit of the Focus on top of the resolved place and tick. The hit is kept only when the tick and statement are resolved and the statement has a hit at that position.
    /// The node is kept only when the run and place are resolved, the place matches the node's code, and the window has a trace event under it (same check as <see cref="FocusNodePolicy"/>). Only one of the two can be held; the hit is looked at first.
    /// </summary>
    private static FocusSnapshot ResolveNodeAndHit(FocusLink link, FocusSnapshot place, IObservationRuns source)
    {
        if (place.RunId is not { } runId || source.FindRun(runId) is not { } run)
        {
            return place;
        }

        if (link.HitSeq is { } hitSeq && place.TickSeq is { } tickSeq && place.BuildId is { } buildId && place.StatementId is { } statementId
            && FocusNodePolicy.HitAt(source, runId, buildId, tickSeq, hitSeq) is { } hit && hit.StatementId == statementId)
        {
            return place with { HitSeq = hitSeq };
        }

        if (link.ExecutionNodeId is { } nodeId && link.HitSeq is null
            && FocusNodePolicy.FindNode(source, runId, nodeId) is { } node
            && FocusNodePolicy.CodeOf(run, node) == new FocusPlace(place.RunId, place.BuildId, place.FileIndex, place.MethodIndex, place.StatementId)
            && FocusNodePolicy.SpanOf(source, run, nodeId) is not null)
        {
            return place with { ExecutionNodeId = nodeId };
        }

        return place;
    }

    private static FocusSnapshot ResolvePlace(FocusLink link, IObservationRuns source)
    {
        var recordingId = link.RecordingId;
        if (link.RunId is not { } runId || source.FindRun(runId) is not { } run)
        {
            return new FocusSnapshot(recordingId, null, null, null, null, null, null);
        }

        var tickSeq = recordingId is null && link.TickSeq is { } pinned && !IsReadableInLive(source, run, pinned) ? null : link.TickSeq;
        // The file is looked up by relative path (the URL does not hold the Map's fileId).
        if (FocusPlacePolicy.Resolve(run, link.BuildId, fileIndex: null, link.ProjectStableKey, link.FileRelativePath) is not { } bound)
        {
            // The read source has neither the build nor a project with the same name. Keep the build and the names and wait (when it arrives, the Focus Place Policy connects it).
            return new FocusSnapshot(recordingId, runId, link.BuildId, null, null, null, tickSeq)
            {
                ProjectStableKey = link.ProjectStableKey,
                FileRelativePath = link.FileRelativePath,
            };
        }

        var place = new FocusSnapshot(recordingId, runId, bound.BuildId, bound.FileIndex, null, null, tickSeq)
        {
            ProjectStableKey = bound.ProjectStableKey,
            FileRelativePath = bound.FileRelativePath,
        };

        // When attached to another build with the same name, do not copy the method and statement indexes (they are numbers of another Map).
        if (bound.BuildId != link.BuildId || bound.FileIndex is not { } fileIndex)
        {
            return place;
        }

        var index = run.FindProject(bound.BuildId)!.Index;
        return place with
        {
            MethodIndex = link.MethodIndex is { } method && method < index.MethodCount(fileIndex) ? link.MethodIndex : null,
            StatementId = link.StatementId is { } statement && index.StatementsOfFile(fileIndex).Contains(statement) ? link.StatementId : null,
        };
    }

    /// <summary>
    /// The outermost of the components that were in the URL but dropped in resolution (the inner ones drop along with it). Null if nothing was dropped.
    /// method and statement are at the same depth and drop separately, so if both dropped, method is reported.
    /// </summary>
    /// <remarks>
    /// While waiting for a project (the resolved build is not in the read source; waits keeping the identity and names), the components of the place are not reported.
    /// The pane keeps saying that it is waiting (<see cref="FocusPlacePolicy.WaitingOf"/>). run and tick are reported even while waiting.
    /// </remarks>
    public static FocusLinkPart? FirstDropped(FocusLink link, FocusSnapshot resolved, IObservationRuns source)
    {
        if (link.RunId is not null && resolved.RunId is null)
        {
            return FocusLinkPart.Run;
        }

        if ((link.BuildId is not null || link.ProjectStableKey is not null) && !IsProjectOpened(resolved, source))
        {
            return link.TickSeq is not null && resolved.TickSeq is null ? FocusLinkPart.Tick : null;
        }

        if (link.FileRelativePath is not null && resolved.FileIndex is null)
        {
            return FocusLinkPart.File;
        }

        if (link.MethodIndex is not null && resolved.MethodIndex is null)
        {
            return FocusLinkPart.Method;
        }

        if (link.StatementId is not null && resolved.StatementId is null)
        {
            return FocusLinkPart.Statement;
        }

        // The node drops along with the place (the place is reported above). Reached only when the place opened but the node alone could not be opened.
        if (link.ExecutionNodeId is not null && link.HitSeq is null && resolved.ExecutionNodeId is null)
        {
            return FocusLinkPart.Node;
        }

        // The tick drops along with the run (the run is reported above). Reached only when the run opened but the tick alone could not be opened.
        if (link.TickSeq is not null && resolved.TickSeq is null)
        {
            return FocusLinkPart.Tick;
        }

        if (link.HitSeq is not null && resolved.HitSeq is null)
        {
            return FocusLinkPart.Hit;
        }

        return null;
    }

    private static bool IsProjectOpened(FocusSnapshot resolved, IObservationRuns source) =>
        resolved is { RunId: { } runId, BuildId: { } buildId } && source.FindRun(runId)?.FindProject(buildId) is not null;

    /// <summary>Whether a snapshot of tick T can be made in a LIVE run (the run is running, and T is in the window or later than the latest. The Seek Policy brings later than the latest back to the latest).</summary>
    private static bool IsReadableInLive(IObservationRuns source, RunState run, ulong tickSeq) =>
        PinnedLiveState.Readability(source, run, tickSeq) == SeekResult.Placed;
}

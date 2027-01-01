using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The place of the Focus when moving between LIVE and Recording (run / build / file / method / statement).</summary>
public sealed record FocusPlace(Guid? RunId, Guid? BuildId, int? FileIndex, int? MethodIndex, int? StatementId)
{
    public static readonly FocusPlace None = new(null, null, null, null, null);
}

/// <summary>
/// Carries over the Focus when switching the read source (live ⇔ Opened Recording) (ui/overview.md「関心（FocusState）と連動規約」).
/// Decides only the destination run (the same run id if it exists, otherwise <see cref="RunFollowPolicy.Default"/>); the place is passed on without being rewritten.
/// <see cref="FocusPlacePolicy"/> resolves the place in the destination run (as is if the same build is there, otherwise searches by name, and waits if there is neither).
/// </summary>
internal static class FocusCarryOver
{
    /// <param name="liveRuns">The live runs (where to look up whether a run is alive when choosing the destination run).</param>
    public static FocusPlace Carry(IObservationRuns target, IReadOnlyList<RunState> liveRuns, FocusState focus)
    {
        var runId = focus.RunId is { } current && target.FindRun(current) is not null
            ? current
            : RunFollowPolicy.Default(target.Runs, liveRuns)?.RunId;
        return new FocusPlace(runId, focus.BuildId, focus.FileIndex, focus.MethodIndex, focus.StatementId);
    }

    /// <summary>
    /// The pinned tick carried over across read sources. Carried over if the destination has the same run (ticks of the same run have the same numbers), otherwise the latest (null).
    /// Fitting it to the readable range of the destination is the job of the Seek Policy.
    /// </summary>
    public static ulong? CarryTick(FocusPlace place, FocusState focus) =>
        place.RunId is { } runId && runId == focus.RunId ? focus.TickSeq : null;

    /// <summary>
    /// The node of the Focus carried over across read sources. Only when the destination has the same run and the place was carried over as is (node numbers of the same run are the same).
    /// The Focus Node Policy checks whether it is in the destination's window.
    /// </summary>
    public static long? CarryNode(FocusPlace place, FocusState focus) => IsSamePlace(place, focus) ? focus.ExecutionNodeId : null;

    /// <summary>The hit of the Focus carried over across read sources. Only when the tick and the place were carried over as is (hits of the same run have the same numbers).</summary>
    public static ulong? CarryHit(FocusPlace place, FocusState focus) =>
        IsSamePlace(place, focus) && CarryTick(place, focus) is not null ? focus.HitSeq : null;

    private static bool IsSamePlace(FocusPlace place, FocusState focus) =>
        place.RunId is not null && place == new FocusPlace(focus.RunId, focus.BuildId, focus.FileIndex, focus.MethodIndex, focus.StatementId);
}

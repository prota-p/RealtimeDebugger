using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The display content of the time position (latest or pinned). Shown in one place, the toolbar.</summary>
/// <param name="TickSeq">The pinned tick (null for the latest).</param>
/// <param name="At">The clock time of the pinned tick (null if the read source does not have the tick).</param>
/// <param name="Behind">The nominal distance from the latest tick of the read source (LIVE = the latest, Recording = the end of the record). Null if unknown.</param>
/// <param name="WindowLeft">In LIVE, the time left until the pinned tick leaves the window (the lower bound assuming activity in every tick). Null in Recording and when it cannot be counted.</param>
internal sealed record TimePositionView(ulong? TickSeq, DateTimeOffset? At, TimeSpan? Behind, TimeSpan? WindowLeft)
{
    public static readonly TimePositionView Latest = new(null, null, null, null);

    /// <summary>When the time left in the window falls below this, the warning color is used.</summary>
    public static readonly TimeSpan WindowLowThreshold = TimeSpan.FromSeconds(30);

    public bool IsPinned => TickSeq is not null;

    public bool IsWindowLow => WindowLeft is { } left && left < WindowLowThreshold;
}

/// <summary>Focus + Read Port → the display content of the time position. The distance and the time left are nominal values of number of ticks × 100 ms (the same conversion as the Timeline's ruler).</summary>
internal static class TimePositionProjection
{
    public static TimePositionView Build(IObservationState store, FocusState focus)
    {
        if (focus.TickSeq is not { } tickSeq)
        {
            return TimePositionView.Latest;
        }

        var runs = FocusRuns.Of(store, focus);
        var latest = focus.RunId is { } runId ? runs.TickRangeOf(runId)?.To : null;
        TimeSpan? behind = latest is { } to && to >= tickSeq ? Nominal(to - tickSeq) : null;

        // The time left concerns the live window. The record of a Recording does not move.
        TimeSpan? windowLeft = focus.Mode == FocusMode.Live && focus.RunId is { } liveRunId && store.FindRun(liveRunId) is { IsRunning: true } run
            && PinnedLiveState.ActiveTicksLeft(store, run, tickSeq) is { } left
                ? Nominal((ulong)left)
                : null;

        // The run read by the mode of the Focus is the snapshot at the tick of the Focus, so the time of its last tick is the time of the pinned tick.
        var at = focus.RunId is { } focusRunId && runs.Runs.FirstOrDefault(run => run.RunId == focusRunId) is { } focusRun && focusRun.TickSeq == tickSeq
            ? focusRun.LastTickAt
            : (DateTimeOffset?)null;

        return new TimePositionView(tickSeq, at, behind, windowLeft);
    }

    private static TimeSpan Nominal(ulong ticks) => TimelineProjection.Elapsed(ticks);
}

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The seek rule (the pure function part of the Focus Policy): fits the tick of the Focus within the recorded range of the run. Null (not specified) is the end of the record.
/// The trigger itself, "the tick of the Focus changed → the store fetches the snapshot of T", belongs to the invisible pane <c>SeekPolicyPane</c>.
/// </summary>
internal static class SeekPolicy
{
    public static ulong Clamp(ulong? requestedTickSeq, ulong fromTickSeq, ulong toTickSeq)
    {
        if (requestedTickSeq is not { } tick)
        {
            return toTickSeq;
        }

        return Math.Clamp(tick, fromTickSeq, toTickSeq);
    }
}

using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>Among the "unreadable" ones in the list, reinterprets the Recording this debugger is writing now as "being written" (the index is written last, so it is unreadable until writing finishes).</summary>
internal static class RecordingListWriting
{
    /// <summary>
    /// <paramref name="writingBefore"/> / <paramref name="writingAfter"/> are the ids from the writer before and after reading the list. Both are checked because, if writing finishes during the read,
    /// the later value alone would show the result from when there was no index as "unreadable".
    /// </summary>
    public static RecordingList Mark(RecordingList list, string? writingBefore, string? writingAfter)
    {
        if (writingBefore is null && writingAfter is null)
        {
            return list;
        }

        return list with
        {
            Unreadable = [.. list.Unreadable.Select(recording =>
                recording.RecordingId == writingBefore || recording.RecordingId == writingAfter
                    ? recording with { Reason = UnreadableRecordingReason.Writing }
                    : recording)],
        };
    }
}

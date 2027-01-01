using RealtimeDebugger.Observation.Public.Notices;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>Snapshot of the copy of Notices: an immutable sequence in ascending order of Sequence, and the same retention limit as Observation.</summary>
/// <remarks>
/// The original is the ring in Observation; the store only copies. They arrive by 2 routes (the read port at construction, and the event), and
/// the event comes from the raiser's thread, so neither order nor uniqueness is guaranteed. The position is decided by Sequence, and the same number is discarded.
/// </remarks>
internal sealed record NoticeState(IReadOnlyList<Notice> Notices, int Capacity)
{
    public static NoticeState Empty(int capacity) => new([], capacity);

    /// <summary>Inserts one item at the position of its Sequence. Returns itself if the number already exists. What exceeds the limit is dropped from the oldest.</summary>
    public NoticeState With(Notice notice)
    {
        var index = Notices.Count;
        while (index > 0 && Notices[index - 1].Sequence >= notice.Sequence)
        {
            if (Notices[index - 1].Sequence == notice.Sequence)
            {
                return this;
            }

            index--;
        }

        var next = new List<Notice>(Notices.Count + 1);
        next.AddRange(Notices.Take(index));
        next.Add(notice);
        next.AddRange(Notices.Skip(index));
        return this with { Notices = Trim(next) };
    }

    public NoticeState WithAll(IEnumerable<Notice> notices)
    {
        var state = this;
        foreach (var notice in notices)
        {
            state = state.With(notice);
        }

        return state;
    }

    private IReadOnlyList<Notice> Trim(List<Notice> notices)
    {
        if (notices.Count > Capacity)
        {
            notices.RemoveRange(0, notices.Count - Capacity);
        }

        return notices;
    }
}

using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The replacement rules of the copy of Notices: inserts at the position by Sequence, discards duplicates, and drops from the oldest beyond the limit.</summary>
public sealed class NoticeStateTests
{
    [Fact]
    public void With_ShouldOrderBySequence_AndIgnoreDuplicates()
    {
        var state = NoticeState.Empty(capacity: 10)
            .With(Notice(2))
            .With(Notice(1))
            .With(Notice(3));

        Assert.Equal([1L, 2L, 3L], state.Notices.Select(notice => notice.Sequence));
        // Even if the initial sync and an event carry the same Notice twice, the copy stays at one (returns itself).
        Assert.Same(state, state.With(Notice(2)));
    }

    [Fact]
    public void With_ShouldDropOldest_WhenCapacityIsExceeded()
    {
        var state = NoticeState.Empty(capacity: 2).WithAll([Notice(1), Notice(2), Notice(3)]);

        Assert.Equal([2L, 3L], state.Notices.Select(notice => notice.Sequence));
        Assert.Equal([2L, 3L], state.With(Notice(1)).Notices.Select(notice => notice.Sequence));
    }

    private static Notice Notice(long sequence) =>
        new(sequence, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, "src/App", null, null, null, 1, null);
}

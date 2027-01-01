using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.WaitPoint;

/// <summary>The held list: the version advances at every change (the sending side sends when the version differs), and the snapshot is in the order of the start number. Only the same wait (start number) is removed.</summary>
public sealed class StoppedThreadRegistryTests
{
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000004");

    [Fact]
    public void Snapshot_ShouldListThreadsInStartOrder_AndAdvanceVersionOnEveryChange()
    {
        var registry = new StoppedThreadRegistry();
        var empty = registry.Snapshot();

        registry.Add(Stopped(threadId: 9, startSeq: 12));
        registry.Add(Stopped(threadId: 7, startSeq: 5));
        var two = registry.Snapshot();
        registry.Remove(threadId: 9, startSeq: 12);
        var one = registry.Snapshot();

        Assert.Empty(empty.Threads);
        Assert.Equal([7, 9], two.Threads.Select(thread => thread.ThreadId));
        Assert.Equal([7], one.Threads.Select(thread => thread.ThreadId));
        Assert.True(empty.Version < two.Version && two.Version < one.Version);
        Assert.Equal(one.Version, registry.Snapshot().Version);
    }

    /// <summary>Another wait of the same thread (with a different start number) is not removed, so that the cleanup of an old wait does not drop the next wait from the list.</summary>
    [Fact]
    public void Remove_ShouldIgnoreADifferentWaitOfTheSameThread()
    {
        var registry = new StoppedThreadRegistry();
        registry.Add(Stopped(threadId: 7, startSeq: 20));
        var before = registry.Snapshot();

        registry.Remove(threadId: 7, startSeq: 3);

        var after = registry.Snapshot();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(20UL, Assert.Single(after.Threads).StartSeq);
    }

    private static StoppedThread Stopped(int threadId, ulong startSeq)
        => new(BuildId, statementId: 3, threadId, monotonicSince: 0, limitMilliseconds: Timeout.Infinite, startSeq, executionNode: null);
}

using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Unit.Observation.Trace;

/// <summary>The Execution Node table of a run: nodes are looked up by tracing the parents from the node number of a hit, and old nodes are discarded by "the tick of last arrival".</summary>
public sealed class ExecutionNodeTableTests
{
    private static readonly Guid BuildId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    private static ExecutionNodeEntry Node(long nodeId, long parentNodeId) => new(BuildId, nodeId, parentNodeId, EntryStatementId: 0, ThreadId: 1);

    private static long[] Ids(IEnumerable<ExecutionNodeEntry> nodes) => [.. nodes.Select(node => node.NodeId)];

    [Fact]
    public void CollectWithAncestors_ShouldReturnEachReachableNodeOnce_ParentsFirst()
    {
        var table = new ExecutionNodeTable();
        // 1 ─ 2 ─ 4, 1 ─ 3, 5 (another root), 7 (its parent 6 is not in the table)
        table.Record([Node(1, 0), Node(2, 1), Node(3, 1), Node(4, 2), Node(5, 0), Node(7, 6)], tickSeq: 5, capacity: 100);

        // Each appears once even if two hits have the same ancestors. Number order = parents first. 3 and 5, which no hit points to, are not returned
        Assert.Equal([1L, 2L, 4L], Ids(table.CollectWithAncestors([4, 2, 4])));

        // 0 (a hit outside any node) and numbers not in the table are skipped. For a node whose parent is not in the table, tracing ends there
        Assert.Equal([7L], Ids(table.CollectWithAncestors([0, 99, 7])));
        Assert.Empty(table.CollectWithAncestors([]));
    }

    [Fact]
    public void CollectWithAncestors_ShouldStopAtNodesTheReaderAlreadyHas()
    {
        var table = new ExecutionNodeTable();
        table.Record([Node(1, 0), Node(2, 1), Node(3, 2), Node(4, 3)], tickSeq: 5, capacity: 100);

        // If the reading side already has 2 (with its ancestors), only 3 and 4 are needed from 4
        Assert.Equal([3L, 4L], Ids(table.CollectWithAncestors([4], alreadyKnown: new HashSet<long> { 2 })));
        Assert.Empty(table.CollectWithAncestors([2], alreadyKnown: new HashSet<long> { 2 }));
    }

    [Fact]
    public void RemoveUnreachable_ShouldDropNodesLastSeenMoreThanAPeriodBeforeTheWindow()
    {
        var table = new ExecutionNodeTable();
        table.Record([Node(1, 0), Node(2, 1)], tickSeq: 5, capacity: 100);
        table.Record([Node(2, 1), Node(3, 2)], tickSeq: 14, capacity: 100);

        // If the head of the window is tick 15, no node arrived only before tick 5 (15 − 10 = 5; nodes that arrived at 5 are kept)
        Assert.Equal(0, table.RemoveUnreachable(oldestRetainedTickSeq: 15));
        // When the head of the window becomes tick 16, node 1, which arrived only at tick 5, is discarded. The resent node 2 stays
        Assert.Equal(1, table.RemoveUnreachable(oldestRetainedTickSeq: 16));
        Assert.Equal([2L, 3L], Ids(table.CollectWithAncestors([1, 3])));

        // Nothing is discarded in the first resend interval of a run
        Assert.Equal(0, table.RemoveUnreachable(oldestRetainedTickSeq: 10));
    }

    /// <summary>The nodes of a held thread are not resent. If they are treated as "arrived now" with their ancestors, they are not swept.</summary>
    [Fact]
    public void Touch_ShouldKeepTheNodesAndTheirAncestors_FromBeingRemoved()
    {
        var table = new ExecutionNodeTable();
        // 1 ─ 2 ─ 3, 1 ─ 4, 5 (another root)
        table.Record([Node(1, 0), Node(2, 1), Node(3, 2), Node(4, 1), Node(5, 0)], tickSeq: 5, capacity: 100);

        // 0 (no node) and numbers not in the table do nothing
        table.Touch([3, 0, 99], tickSeq: 20);

        Assert.Equal(2, table.RemoveUnreachable(oldestRetainedTickSeq: 20));
        Assert.Equal([1L, 2L, 3L], Ids(table.CollectWithAncestors([3, 4, 5])));
    }

    [Fact]
    public void IsSweepDue_ShouldBeTrueOncePerPeriod()
    {
        var table = new ExecutionNodeTable();

        Assert.Equal(
            [true, false, false, true, false, true],
            new ulong[] { 3, 4, 9, 10, 19, 20 }.Select(table.IsSweepDue));
    }

    [Fact]
    public void Record_ShouldEvictOldestTenthOfCapacity_WhenOverCapacity()
    {
        var table = new ExecutionNodeTable();
        Assert.Empty(table.Record([.. Enumerable.Range(1, 10).Select(id => Node(id, 0))], tickSeq: 5, capacity: 20));
        // Node 1 is resent and becomes newer
        Assert.Empty(table.Record([Node(1, 0), .. Enumerable.Range(11, 9).Select(id => Node(id, 0))], tickSeq: 6, capacity: 20));
        Assert.Equal(19, table.Count);

        // There are now 21, exceeding the limit (20). Nodes are discarded down to 18 (90% of the limit), oldest tick of last arrival first → then in number order
        var evicted = table.Record([Node(20, 0), Node(21, 0)], tickSeq: 7, capacity: 20);

        Assert.Equal([2L, 3L, 4L], Ids(evicted));
        Assert.Equal(18, table.Count);
        Assert.True(table.TryGet(1, out _));
        Assert.False(table.TryGet(2, out _));
    }

    [Fact]
    public void Restore_ShouldBuildAReadOnlyTableOfTheGivenNodes()
    {
        var table = ExecutionNodeTable.Restore([Node(1, 0), Node(2, 1)]);

        Assert.Equal(2, table.Count);
        Assert.Equal([1L, 2L], Ids(table.CollectWithAncestors([2])));
    }
}

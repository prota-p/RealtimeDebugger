using RealtimeDebugger.Tests.Fixtures.Protocol;
using System.Threading.Tasks;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

public sealed class LatestTraceValueSnapshotCacheTests
{
    [Fact]
    public void TryGetEntry_ShouldReturnFalse_WhenStatementNeverHit()
    {
        var cache = CreateCache(statementCount: 4);

        var found = cache.TryGetEntry(1, out _);

        Assert.False(found);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void TryGetEntry_ShouldReturnFalse_WhenStatementIsOutOfRange(int statementId)
    {
        var cache = CreateCache(statementCount: 4);
        cache.Publish(0, CreateEntry([1]));

        var found = cache.TryGetEntry(statementId, out _);

        Assert.False(found);
    }

    [Fact]
    public void TryGetEntry_ShouldDistinguishNullValue_FromNoSnapshot()
    {
        var cache = CreateCache(statementCount: 4);

        cache.Publish(1, CreateEntry([null, "hello", 42]));
        var found = cache.TryGetEntry(1, out var entry);

        Assert.True(found);
        Assert.Equal(3, entry.Values.Length);
        Assert.Null(entry.Values[0]);
        Assert.Equal("hello", entry.Values[1]);
        Assert.Equal(42, entry.Values[2]);
    }

    [Fact]
    public void Publish_ShouldAtomicallyReplaceEntireEntry_WithoutMixingOldAndNewValues()
    {
        var cache = CreateCache(statementCount: 4);
        cache.Publish(2, CreateEntry(["first-a", "first-b"], epoch: 1));

        cache.Publish(2, CreateEntry(["second-a", "second-b"], epoch: 2));
        cache.TryGetEntry(2, out var entry);

        Assert.Equal("second-a", entry.Values[0]);
        Assert.Equal("second-b", entry.Values[1]);
        Assert.Equal(2, entry.TracepointActivationEpoch);
    }

    [Fact]
    public void Publish_ShouldNotAffectOtherStatements()
    {
        var cache = CreateCache(statementCount: 4);
        cache.Publish(0, CreateEntry(["untouched"]));

        cache.Publish(1, CreateEntry(["other"]));

        cache.TryGetEntry(0, out var entryZero);
        Assert.Equal("untouched", entryZero.Values[0]);
    }

    [Fact]
    public void ClearIfSame_ShouldClearSlot_WhenEntryIsStillTheConfirmedOne()
    {
        var cache = CreateCache(statementCount: 4);
        var stale = CreateEntry(["stale"], epoch: 1);
        cache.Publish(1, stale);

        var cleared = cache.ClearIfSame(1, stale);

        Assert.True(cleared);
        Assert.False(cache.TryGetEntry(1, out _));
    }

    [Fact]
    public void ClearIfSame_ShouldNotClearNewerEntry_PublishedAfterConfirmation()
    {
        // The race where a new TraceHit publishes after cleanup has confirmed that an entry is invalid.
        // ClearIfSame clears only the entry it confirmed itself and keeps the new entry (so that the new generation is not missed).
        var cache = CreateCache(statementCount: 4);
        var confirmedStale = CreateEntry(["stale"], epoch: 1);
        cache.Publish(1, confirmedStale);
        var fresh = CreateEntry(["fresh"], epoch: 2);
        cache.Publish(1, fresh);

        var cleared = cache.ClearIfSame(1, confirmedStale);

        Assert.False(cleared);
        Assert.True(cache.TryGetEntry(1, out var remaining));
        Assert.Same(fresh, remaining);
    }

    [Fact]
    public void TryGetEntry_ShouldKeepReturnedEntryImmutable_WhenNewerEntryIsPublished()
    {
        // Inspect fixes the query target by getting the entry reference once. A later publish does not affect the entry already obtained.
        var cache = CreateCache(statementCount: 4);
        cache.Publish(1, CreateEntry(["fixed"], epoch: 1));
        cache.TryGetEntry(1, out var fixedEntry);

        cache.Publish(1, CreateEntry(["newer"], epoch: 1));

        Assert.Equal("fixed", fixedEntry.Values[0]);
    }

    [Fact]
    public async Task ConcurrentReadAndPublish_ShouldNeverObserveATornSnapshot()
    {
        var cache = CreateCache(statementCount: 1);
        cache.Publish(0, CreateEntry([0, 0], epoch: 0));

        var cancellationTokenSource = new System.Threading.CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            var generation = 1;
            while (!cancellationTokenSource.IsCancellationRequested)
            {
                // Atomically swaps in two values of the same generation and the epoch as one entry.
                // Whichever generation the reader reads, the values inside the entry must always match.
                cache.Publish(0, CreateEntry([generation, generation], epoch: generation));
                generation++;
            }
        }, TestContext.Current.CancellationToken);

        var readerFailures = 0;
        for (var i = 0; i < 20_000; i++)
        {
            if (cache.TryGetEntry(0, out var entry)
                && (!Equals(entry.Values[0], entry.Values[1]) || !Equals(entry.Values[0], entry.TracepointActivationEpoch)))
            {
                readerFailures++;
            }
        }

        cancellationTokenSource.Cancel();
        await writer;

        Assert.Equal(0, readerFailures);
    }

    private static LatestTraceValueSnapshot CreateEntry(object?[] values, int epoch = 1)
        => new(values, CaptureContextToken.None, epoch);

    private static LatestTraceValueSnapshotCache CreateCache(int statementCount)
    {
        var map = InstrumentationMapFactory.Map(projectName: "TestProject");

        for (var i = 0; i < statementCount; i++)
        {
            map.StatementMappings.Add(InstrumentationMapFactory.Statement());
        }

        return new LatestTraceValueSnapshotCache(map);
    }
}

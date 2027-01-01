using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Support.ObservationRunStoreInputs;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The copy of the usage of a run: replaced only when it was read in the copy of a tick, read once per second, and not held for an ended run.</summary>
public sealed class ObservationRunStoreUsageTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddSeconds(10);

    [Fact]
    public void ApplyTick_ShouldReplaceUsage_OnlyWhenTheTickCarriesAReading()
    {
        var store = new ObservationRunStore();
        var first = Usage(hits: 10);

        store.ApplyTick(Tick(1, Start, new UsageReading(first)), NoSource);
        store.ApplyTick(Tick(2, Start.AddMilliseconds(100), usage: null), NoSource);

        Assert.Same(first, store.FindRun(RunId)!.Usage);

        store.ApplyTick(Tick(3, Start.AddSeconds(1), new UsageReading(null)), NoSource);

        Assert.Null(store.FindRun(RunId)!.Usage);
    }

    /// <summary>Read once per second (counted by the time of ticks). A run not read yet and a run whose time went back are read immediately.</summary>
    [Fact]
    public void IsUsageDue_ShouldAllowOneReadPerSecond()
    {
        var store = new ObservationRunStore();
        Assert.True(store.IsUsageDue(RunId, Start));

        store.ApplyTick(Tick(1, Start, new UsageReading(Usage(hits: 1))), NoSource);

        Assert.False(store.IsUsageDue(RunId, Start.AddMilliseconds(100)));
        Assert.False(store.IsUsageDue(RunId, Start.AddMilliseconds(999)));
        Assert.True(store.IsUsageDue(RunId, Start.AddSeconds(1)));
        Assert.True(store.IsUsageDue(RunId, Start.AddSeconds(-5)));
    }

    /// <summary>An ended run does not keep the last value and has no usage. When the same run reconnects, it is read immediately at the next tick.</summary>
    [Fact]
    public void MarkTerminated_ShouldDropUsage_AndReadAgainAfterReconnecting()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyTick(Tick(1, Start, new UsageReading(Usage(hits: 1))), NoSource);

        store.MarkTerminated(RunId);

        Assert.Null(store.FindRun(RunId)!.Usage);

        store.ApplyRegistration(Registration());

        Assert.True(store.IsUsageDue(RunId, Start.AddMilliseconds(100)));
    }

    private static ObservationUsageSummary Usage(long hits) =>
        new(3, new UsageAmount(hits, 4_096), null, new CycleUsage(8_000, 100_000), null, [], []);

    private static ProjectSourceSnapshot NoSource(Guid buildId) => new(@"C:\repo\src\App", null, []);

    private static ObservationTickSnapshot Tick(ulong tickSeq, DateTimeOffset at, UsageReading? usage) =>
        new(RunId, ProcessId: 4242, RunStartedAt: DateTimeOffset.UnixEpoch, TickSeq: tickSeq, Timestamp: at, Projects: [], Unrecorded: [], usage);
}

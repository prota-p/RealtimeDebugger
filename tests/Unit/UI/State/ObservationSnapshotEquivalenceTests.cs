using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>
/// The identity (round-trip identity) between "the Observation Snapshot at tick T" (made by Observation by folding) and "the snapshot of the store that copied live ticks up to T".
/// Locks in the premise that lets a seek replace the snapshot of the store through the same apply path as live, by checking it against the rules of the UI store.
/// </summary>
public sealed class ObservationSnapshotEquivalenceTests
{
    private const int StatementCount = 6;
    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();
    private static readonly IReadOnlyDictionary<int, WaitedStatement> NoWaited = new Dictionary<int, WaitedStatement>();
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111199");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222299");

    /// <summary>The input of one tick: the statements hit in this tick, and the TraceHits in the order they arrived.</summary>
    private sealed record Tick(ulong TickSeq, int[] Executed, TraceHitEntry[] Hits);

    private static readonly IReadOnlyList<Tick> Ticks =
    [
        new(10, [0, 1], [Hit(0, "a10"), Hit(1, "b10")]),
        new(11, [1], [Hit(1, "b11-first"), Hit(1, "b11-last")]),
        new(12, [2, 3], [Hit(3, "d12")]),
        new(14, [0], []),
        new(15, [4], [Hit(4, "e15"), Hit(0, "a15")]),
    ];

    [Theory]
    [InlineData(10ul)]
    [InlineData(12ul)]
    [InlineData(13ul)]
    [InlineData(15ul)]
    public void Snapshot_ShouldEqualStoreState_BuiltFromLiveTicks_UpToTheSameTick(ulong at)
    {
        var store = new ObservationRunStore();
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 64, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 2));
        var lastHit = new ulong[StatementCount];

        foreach (var tick in Ticks)
        {
            // Observation side: records both layers (in the same order as live tick processing). The folding of Layer 2 is done here, and what is returned is its changes.
            recorder.Record(BitsOf(tick.Executed), tick.TickSeq, TimeOf(tick.TickSeq));
            var changes = recorder.RecordTraceTick(tick.TickSeq, TimeOf(tick.TickSeq), tick.Hits, []);

            // UI side: copies only the ticks up to T (a tick carries "all current hits", so it is built cumulatively).
            if (tick.TickSeq > at)
            {
                continue;
            }

            foreach (var statementId in tick.Executed)
            {
                lastHit[statementId] = tick.TickSeq;
            }

            var statements = Enumerable.Range(0, StatementCount).Select(id => new StatementHitSnapshot(id, lastHit[id])).ToArray();
            var activity = new ProjectActivitySnapshot(
                BuildId, "App", Map(), [new FileActivitySnapshot(0, lastHit.Max(), statements)], changes, NoHeld, NoWaited, LossCount: 0);
            store.ApplyTick(new ObservationTickSnapshot(RunId, 4242, DateTimeOffset.UnixEpoch, tick.TickSeq, TimeOf(tick.TickSeq), [activity], []), _ => new ProjectSourceSnapshot(@"C:\repo\src\App", null, []));
        }

        var snapshot = recorder.CaptureSnapshot(at);
        var project = store.FindRun(RunId)!.FindProject(BuildId)!;

        Assert.NotNull(snapshot);
        for (var statementId = 0; statementId < StatementCount; statementId++)
        {
            Assert.Equal(project.LastHitSeqOfStatement(statementId), snapshot.LastHitSeqOf(statementId));

            // The store that copied the LIVE increments (the changes carried by ticks) and the folding of a seek give the same value. There is one implementation of the folding, so the values themselves are equal.
            Assert.Equal(project.LatestRecordedValueOf(statementId), snapshot.LatestTraceOf(statementId));
            Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(statementId));
        }

        // The apply path of a seek: a project with the whole snapshot placed has the same values in the same fields as a project copied live up to T.
        var replaced = new RunProjectState(BuildId, "App", Map(), new ProjectSourceSnapshot(@"C:\repo\src\App", null, []));
        replaced.ApplySnapshot(snapshot);
        for (var statementId = 0; statementId < StatementCount; statementId++)
        {
            Assert.Equal(project.LastHitSeqOfStatement(statementId), replaced.LastHitSeqOfStatement(statementId));
            Assert.Equal(project.LatestRecordedValueOf(statementId), replaced.LatestRecordedValueOf(statementId));
            Assert.NotEqual(LatestTraceStatus.Unknown, replaced.LatestValueStatusOf(statementId));
        }

        Assert.Same(snapshot.Held, replaced.Held);
        Assert.Same(snapshot.Waited, replaced.Waited);
    }

    /// <summary>Replacing the snapshot leaves nothing of the previous one (seeking backwards). Hits and values after T disappear, and "unknown" of Layer 2 is copied as is from the snapshot.</summary>
    [Fact]
    public void ApplySnapshot_ShouldReplaceEverything_WhenSeekingBackwards()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 64, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        foreach (var tick in Ticks)
        {
            recorder.Record(BitsOf(tick.Executed), tick.TickSeq, TimeOf(tick.TickSeq));
            recorder.RecordTraceTick(tick.TickSeq, TimeOf(tick.TickSeq), tick.Hits, []);
        }

        var project = new RunProjectState(BuildId, "App", Map(), new ProjectSourceSnapshot(@"C:\repo\src\App", null, []));
        project.ApplySnapshot(recorder.CaptureSnapshot(15)!);
        Assert.Equal(15UL, project.LastHitSeqOfStatement(4));
        Assert.Equal("a15", project.LatestRecordedValueOf(0)!.Hit.Locals[0].Summary);

        project.ApplySnapshot(recorder.CaptureSnapshot(11)!);

        Assert.Equal(0UL, project.LastHitSeqOfStatement(4));
        Assert.Equal("a10", project.LatestRecordedValueOf(0)!.Hit.Locals[0].Summary);
        Assert.Null(project.LatestRecordedValueOf(4));
    }

    private static TraceHitEntry Hit(int statementId, string summary) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", summary, VariableKind.Primitive, [])]);

    private static DateTimeOffset TimeOf(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100.0);

    private static int[] BitsOf(int[] statementIds)
    {
        var words = new int[(StatementCount + 31) / 32];
        foreach (var statementId in statementIds)
        {
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        return words;
    }

    /// <summary>A Map with 1 file and 6 statements.</summary>
    private static ProjectInstrumentationMap Map() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            files: [InstrumentationMapFactory.File("Program.cs")],
            statements: [.. Enumerable.Range(0, StatementCount).Select(_ => InstrumentationMapFactory.Statement(fileId: 0))]);
}

using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;

using ProtocolVariableNode = RealtimeDebugger.Protocol.Messages.VariableNode;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>
/// The usage that arrived in ticks becomes the current value of the run (`Observation Usage`). It looks at the latest 30 cycles, and for each amount says the value of the highest tick and the limit.
/// </summary>
public sealed class ObservationTickProcessorUsageTests
{
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000007");
    private static readonly Guid BuildA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid BuildB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly Guid UnknownBuild = Guid.Parse("eeeeeeee-0000-4000-8000-000000000009");
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-20T12:00:00+00:00");

    private const long CycleNanos = 100_000_000;

    [Fact]
    public void Usage_ShouldBeAbsent_UntilATickCarriesIt_AndAfterTheRunEnds()
    {
        var (processor, process) = Create();

        // For a tick that carries no usage (an old debuggee), it is "absent" instead of claiming 0.
        var withoutUsage = Tick(1);
        withoutUsage.Usage = null;
        processor.Process(ClientId, withoutUsage);
        Assert.Null(process.CaptureUsage());

        processor.Process(ClientId, Tick(2));
        Assert.NotNull(process.CaptureUsage());

        // A run that ended does not keep its last value as the current value.
        process.MarkEnded();
        Assert.Null(process.CaptureUsage());
    }

    [Fact]
    public void Usage_ShouldReportTheHighestTick_ForEventsTickBytesAndCycle()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1, usage => { usage.TraceEventCount = 5000; usage.TickBytes = 900; usage.LongestCycleNanos = 8_000_000; }));
        processor.Process(ClientId, Tick(2, usage => { usage.TraceEventCount = 12; usage.TickBytes = 20_000_000; usage.LongestCycleNanos = 130_000_000; }));
        // A tick without trace events has no size.
        processor.Process(ClientId, Tick(3, usage => usage.TraceEventCount = 0));

        var usage = process.CaptureUsage()!;

        // A value over the limit is said as is (so that it is known how much it exceeds).
        Assert.Equal(3, usage.WindowSeconds);
        Assert.Equal(new UsageAmount(5000, 4096), usage.TraceEvents);
        Assert.Equal(new UsageAmount(20_000_000, 16_711_680), usage.TickBytes);
        Assert.Equal(new CycleUsage(130_000, 100_000), usage.Cycle);
    }

    [Fact]
    public void Usage_ShouldNotReportTickBytes_WhenNoTickInTheWindowHadTraceEvents()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1));

        Assert.Null(process.CaptureUsage()!.TickBytes);
    }

    [Fact]
    public void Usage_ShouldForgetTicksOlderThanThirtyCycles_AndCountMissingCyclesAsNothing()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1, usage =>
        {
            usage.TraceEventCount = 4000;
            usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = 7, TotalNanos = 50_000_000 });
        }));

        // Up to the 30th cycle (tick 30) it is inside the window. The cycles in between did not arrive, so they add nothing.
        processor.Process(ClientId, Tick(30, usage => usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = 7, TotalNanos = 2_000_000 })));
        var inside = process.CaptureUsage()!;
        Assert.Equal(4000, inside.TraceEvents.Used);
        Assert.Equal(new ThreadCaptureUsage(7, 52_000, 3_000_000), inside.BusiestThread);

        // At the 31st cycle, tick 1 leaves the window.
        processor.Process(ClientId, Tick(31));
        var outside = process.CaptureUsage()!;
        Assert.Equal(0, outside.TraceEvents.Used);
        Assert.Equal(new ThreadCaptureUsage(7, 2_000, 3_000_000), outside.BusiestThread);
    }

    [Fact]
    public void Usage_ShouldNameTheThread_ThatSpentTheMostTimeOverTheWindow()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1, usage =>
        {
            usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = 3, TotalNanos = 9_000_000 });
            usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = 8, TotalNanos = 5_000_000 });
        }));
        processor.Process(ClientId, Tick(2, usage => usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = 8, TotalNanos = 6_000_000 })));

        // In a single cycle thread 3 is longer, but in the total of the window it is thread 8.
        Assert.Equal(new ThreadCaptureUsage(8, 11_000, 3_000_000), process.CaptureUsage()!.BusiestThread);

        var (idleProcessor, idleProcess) = Create();
        idleProcessor.Process(ClientId, Tick(1));
        Assert.Null(idleProcess.CaptureUsage()!.BusiestThread);
    }

    [Fact]
    public void Usage_ShouldSumEachStatement_AndSplitItsBytesIntoLocalsAndEachWatchExpression()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1, usage => usage.CaptureTimes.Add(CaptureTimes(BuildA, (4, 3_000, 2_000))), Hit(BuildA, 4, seq: 1)));
        processor.Process(ClientId, Tick(2, usage => usage.CaptureTimes.Add(CaptureTimes(BuildA, (4, 5_000, 5_000))), Hit(BuildA, 4, seq: 2)));

        var statement = Assert.Single(process.CaptureUsage()!.HeaviestStatements);

        // The amount is counted the same way as the limit of the Flight Recorder: 64 per hit + 72 per value + characters (name, type, summary) × 2.
        // x of Locals = 72 + 2 × (1 + 5 + 1) = 86, the expression History = 72 + 2 × (7 + 11 + 9) = 126, and the expression x, which is the Locals variable itself, is 8 for one reference.
        Assert.Equal(
            new StatementUsage("src/P0", BuildA, 4, Hits: 2, CaptureMicros: 8, LongestCaptureMicros: 5, Bytes: 568, LocalsBytes: 172, []),
            statement with { WatchExpressions = [] });
        Assert.Equal([new WatchExpressionUsage("History", 252), new WatchExpressionUsage("x", 16)], statement.WatchExpressions);
    }

    [Fact]
    public void Usage_ShouldListTheTenHeaviestStatements_HeaviestFirst()
    {
        var (processor, process) = Create();
        var message = Tick(1);
        for (var statementId = 0; statementId < 12; statementId++)
        {
            // The larger the statement number, the more hits (= the larger the amount).
            for (var i = 0; i <= statementId; i++)
            {
                message.TraceEvents.Add(Hit(BuildA, statementId, seq: (ulong)message.TraceEvents.Count + 1));
            }
        }

        processor.Process(ClientId, message);

        Assert.Equal(
            [11, 10, 9, 8, 7, 6, 5, 4, 3, 2],
            process.CaptureUsage()!.HeaviestStatements.Select(statement => statement.StatementId));
    }

    [Fact]
    public void CaptureTimeRows_ThatCannotBeResolved_ShouldBeSkipped()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1, usage =>
        {
            // A project that is not registered, a statement outside the Map, a broken BuildId. Usage is not a fact, so they are skipped without leaving a mark.
            usage.CaptureTimes.Add(CaptureTimes(UnknownBuild, (0, 1_000, 1_000)));
            usage.CaptureTimes.Add(CaptureTimes(BuildA, (99, 1_000, 1_000)));
            usage.CaptureTimes.Add(new ProjectCaptureTime { BuildId = Google.Protobuf.ByteString.CopyFrom(1, 2, 3) });
        }));

        Assert.Empty(process.CaptureUsage()!.HeaviestStatements);
        Assert.Empty(process.Unrecorded);
    }

    [Fact]
    public void SeekBack_ShouldSayNotYetFull_WhileTheWindowIsFilling()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1));
        processor.Process(ClientId, Tick(2));
        processor.Process(ClientId, Tick(3));

        // The window is 64 cycles (6.4 seconds). It has run for only 3 cycles so far.
        var seekBack = Assert.Single(process.CaptureUsage()!.SeekBack);
        Assert.Equal(("src/P0", BuildA, SeekBackShortenedBy.NotYetFull), (seekBack.Project, seekBack.BuildId, seekBack.ShortenedBy));
        Assert.Equal(0.2, seekBack.Seconds, precision: 6);
        Assert.Equal(6.4, seekBack.WindowSeconds, precision: 6);
        // Even before it shortens, it says how close the trace is to the limit (0 because there are no hits).
        Assert.Equal(new UsageAmount(0, 1 << 20), seekBack.TraceMemory);
        // A project whose session trace-log has not been written yet has no time it can go back to with files.
        Assert.Null(seekBack.SessionFiles);
    }

    [Fact]
    public void SeekBack_ShouldSayHowFarTheSessionFilesReach_FromWhatTheWriterReported()
    {
        var (processor, process) = Create();
        processor.Process(ClientId, Tick(1));
        processor.Process(ClientId, Tick(3));
        var latestAt = process.GetProject(BuildA)!.FlightRecorder.CaptureSeekBackRange().From!.Value.AddSeconds(0.2);

        // The writer says the time it started writing the oldest remaining file, the number of cycles to keep, and the reason it is short
        process.GetProject(BuildA)!.ReportSessionFiles(new SessionFileRange(latestAt.AddSeconds(-90), 6_000, SeekBackShortenedBy.FileSize));

        var files = Assert.Single(process.CaptureUsage()!.SeekBack).SessionFiles!;
        Assert.Equal(90, files.Seconds, precision: 6);
        Assert.Equal(600, files.WindowSeconds, precision: 6);
        Assert.Equal(SeekBackShortenedBy.FileSize, files.ShortenedBy);
    }

    [Fact]
    public void SeekBack_ShouldSayNothing_WhenTheWindowIsFull()
    {
        var (processor, process) = Create(new FlightRecorderRetention(RingTicks: 4, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        for (var tickSeq = 1UL; tickSeq <= 6; tickSeq++)
        {
            processor.Process(ClientId, Tick(tickSeq));
        }

        // Ticks 3 to 6 remain in the window.
        var seekBack = Assert.Single(process.CaptureUsage()!.SeekBack);
        Assert.Null(seekBack.ShortenedBy);
        Assert.Equal(0.3, seekBack.Seconds, precision: 6);
        Assert.Equal(0.4, seekBack.WindowSeconds, precision: 6);
    }

    [Fact]
    public void SeekBack_ShouldSayMemory_WhenTraceRecordsWereDroppedByTheMemoryLimit()
    {
        // A tick with one hit without values is 192 bytes. With a limit of 500, only 2 ticks can be held.
        var (processor, process) = Create(new FlightRecorderRetention(RingTicks: 64, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 500, CheckpointIntervalTicks: 0));
        for (var tickSeq = 1UL; tickSeq <= 4; tickSeq++)
        {
            var hit = new TraceEvent { Hit = new TraceHitBody(), TimestampUnixMicros = Start.ToUnixTimeMilliseconds() * 1000, BuildIdGuid = BuildA, StatementId = 1, Seq = tickSeq };
            processor.Process(ClientId, Tick(tickSeq, null, hit));
        }

        // The execution records exist from tick 1, but going back with values is possible only from tick 3.
        var seekBack = Assert.Single(process.CaptureUsage()!.SeekBack);
        Assert.Equal(SeekBackShortenedBy.Memory, seekBack.ShortenedBy);
        Assert.Equal(0.1, seekBack.Seconds, precision: 6);
        // What remains is 2 ticks (192 × 2).
        Assert.Equal(new UsageAmount(384, 500), seekBack.TraceMemory);
    }

    [Fact]
    public void SeekBack_ShouldListEveryProjectOfTheRun()
    {
        var (processor, process) = Create(retention: null, BuildA, BuildB);
        processor.Process(ClientId, Tick(1));

        // B has never been executed (the time it can go back is 0).
        Assert.Equal(
            [("src/P0", 0.0), ("src/P1", 0.0)],
            process.CaptureUsage()!.SeekBack.Select(seekBack => (seekBack.Project!, seekBack.Seconds)));
    }

    private static (ObservationTickProcessor Processor, ObservedProcess Process) Create(FlightRecorderRetention? retention = null, params Guid[] buildIds)
    {
        var repository = new ProcessRepository();
        var builder = new ObservedProcessBuilder().WithWebSocketClientId(ClientId);
        var index = 0;
        foreach (var buildId in buildIds.Length == 0 ? [BuildA] : buildIds)
        {
            builder.WithProject(buildId, statementCount: 32, projectStableKey: $"src/P{index++}", flightRecorderRetention: retention);
        }

        var process = builder.RegisterTo(repository);
        var processor = ObservationServiceFactory.CreateObservationTickProcessor(repository, ObservationServiceFactory.CreateNoticeStore());
        return (processor, process);
    }

    /// <summary>A tick that executes statement 0 of project A and carries usage. The cycle is 100 ms, and the time also advances 100 ms per tick.</summary>
    private static ObservationTickMessage Tick(ulong tickSeq, Action<ObservationUsage>? configure = null, params TraceEvent[] traceEvents)
    {
        var message = new ObservationTickMessage
        {
            TickSeq = tickSeq,
            TimestampUnixMs = Start.ToUnixTimeMilliseconds() + ((long)tickSeq * 100),
            Usage = new ObservationUsage { TraceEventLimit = 4096, TickByteLimit = 16_711_680, CycleIntervalNanos = CycleNanos },
        };
        var snapshot = new ProjectExecutionActivitySnapshot { BuildIdGuid = BuildA };
        snapshot.ExecutedBits.Add(0b1);
        message.ExecutionActivitySnapshots.Add(snapshot);
        message.TraceEvents.Add(traceEvents);
        configure?.Invoke(message.Usage);
        return message;
    }

    /// <summary>A hit that has <c>x</c> in Locals, and as expressions <c>History</c> and <c>x</c>, which is the Locals variable itself.</summary>
    private static TraceEvent Hit(Guid buildId, int statementId, ulong seq)
    {
        var body = new TraceHitBody();
        body.Locals.Add(Node("x", "Int32", "1"));
        body.WatchExpressions.Add(new WatchExpressionValue { Node = Node("History", "List<Int32>", "Count = 3") });
        body.WatchExpressions.Add(new WatchExpressionValue { LocalIndex = 0 });
        return new TraceEvent
        {
            Hit = body,
            TimestampUnixMicros = Start.ToUnixTimeMilliseconds() * 1000,
            BuildIdGuid = buildId,
            StatementId = statementId,
            ThreadId = 7,
            Seq = seq,
        };
    }

    private static ProtocolVariableNode Node(string name, string typeName, string summary)
        => new() { Name = name, TypeName = typeName, Summary = summary, Kind = VariableKind.Primitive, EvaluationStatus = EvaluationStatus.Ok };

    private static ProjectCaptureTime CaptureTimes(Guid buildId, params (int StatementId, long TotalNanos, long LongestNanos)[] statements)
    {
        var times = new ProjectCaptureTime { BuildIdGuid = buildId };
        foreach (var (statementId, totalNanos, longestNanos) in statements)
        {
            times.Statements.Add(new StatementCaptureTime { StatementId = statementId, TotalNanos = totalNanos, LongestNanos = longestNanos });
        }

        return times;
    }
}

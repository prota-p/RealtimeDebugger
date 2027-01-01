using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using ObservationUsage = RealtimeDebugger.Protocol.Messages.ObservationUsage;

namespace RealtimeDebugger.Tests.Benchmarks.Observation;

/// <summary>
/// A simple measurement of the constant recording of the Flight Recorder (Record: copy + append to the ring + folding on eviction) and of Freeze (Capture).
/// Record runs only once per tick (every 100ms by default), so the order-of-magnitude guard is set at "an order negligible against the tick interval".
/// </summary>
/// <remarks>
/// It is explicit to exclude it from normal test runs. Example:
/// <c>dotnet run --project tests/Benchmarks/RealtimeDebugger.Tests.Benchmarks.csproj -c Release -- -class "RealtimeDebugger.Tests.Benchmarks.Observation.FlightRecorderHotPathBenchmarks" -explicit only</c>
/// </remarks>
public sealed class FlightRecorderHotPathBenchmarks
{
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000004");

    private const int StatementCount = 20_000;
    private const int HitsPerTick = 500;
    private const int RingTicks = 3_000;

    [Fact(Explicit = true)]
    public void RecordAndCapture_ShouldStayWithinTimeGuard()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks, MemoryLimitBytes: 64L * 1024 * 1024, TraceMemoryLimitBytes: 64L * 1024 * 1024, CheckpointIntervalTicks: 0));
        var words = BuildDiffWords();
        var baseTime = DateTimeOffset.UtcNow;

        // Fills the ring to reach the steady state (the worst case, where eviction + folding into the Baseline runs at every Record).
        ulong tick = 0;
        for (var i = 0; i < RingTicks; i++)
        {
            recorder.Record(words, ++tick, baseTime);
        }

        const int recordIterations = 10_000;
        var bestRecordNsPerOp = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < recordIterations; i++)
            {
                recorder.Record(words, ++tick, baseTime);
            }

            stopwatch.Stop();
            bestRecordNsPerOp = Math.Min(bestRecordNsPerOp, stopwatch.Elapsed.TotalNanoseconds / recordIterations);
        }

        const int captureIterations = 10;
        var bestCaptureMs = double.MaxValue;
        for (var i = 0; i < captureIterations; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            var history = recorder.Capture();
            stopwatch.Stop();
            Assert.Equal(RingTicks, history.Diffs.Count);
            bestCaptureMs = Math.Min(bestCaptureMs, stopwatch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine(
            $"FlightRecorder Record (steady-state, {StatementCount} statements / {HitsPerTick} hits/tick / ring {RingTicks}): {bestRecordNsPerOp:F0} ns/op");
        Console.WriteLine($"FlightRecorder Capture (full ring {RingTicks} diffs): {bestCaptureMs:F3} ms");

        // Order-of-magnitude guard: Record is under 1/1000 of the tick interval (100ms), and Capture is under 100ms as a one-time operation.
        Assert.True(bestRecordNsPerOp < 100_000, $"Record took {bestRecordNsPerOp:F0} ns/op (>= 100µs)");
        Assert.True(bestCaptureMs < 100, $"Capture took {bestCaptureMs:F3} ms (>= 100ms)");
    }

    private const int TraceHitsPerTick = 4_096;
    private const int VariablesPerHit = 5;

    /// <summary>A simple measurement of the constant recording of Layer 2 (RecordTraceTick: building the record + estimating bytes + append to the ring + eviction by the memory limit) and of Capture of both layers.</summary>
    /// <remarks>The worst case, where every tick is full at the TraceEventBuffer limit on the debuggee side (4,096 events / flush). The number of ticks retained at the default 64MB is also shown.</remarks>
    [Fact(Explicit = true)]
    public void RecordTraceTickAndCapture_ShouldStayWithinTimeGuard()
    {
        const long traceMemoryLimitBytes = 64L * 1024 * 1024;
        var recorder = new ProjectFlightRecorder(
            StatementCount,
            new FlightRecorderRetention(RingTicks, MemoryLimitBytes: 64L * 1024 * 1024, TraceMemoryLimitBytes: traceMemoryLimitBytes, CheckpointIntervalTicks: 0));
        var words = BuildDiffWords();
        var hits = BuildTraceHits();
        var baseTime = DateTimeOffset.UtcNow;

        // Records both layers every tick, to reach the state where Layer 2 constantly evicts by the memory limit.
        ulong tick = 0;
        for (var i = 0; i < 200; i++)
        {
            ++tick;
            recorder.Record(words, tick, baseTime);
            recorder.RecordTraceTick(tick, baseTime, hits, []);
        }

        var bytesPerRecord = recorder.Capture().TraceTickRecords[^1].EstimatedBytes;

        const int recordIterations = 2_000;
        var bestRecordNsPerOp = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < recordIterations; i++)
            {
                recorder.RecordTraceTick(++tick, baseTime, hits, []);
            }

            stopwatch.Stop();
            bestRecordNsPerOp = Math.Min(bestRecordNsPerOp, stopwatch.Elapsed.TotalNanoseconds / recordIterations);
        }

        // The usage of the same tick (counts the number and amount of hits per statement). Tick processing does this every tick alongside RecordTraceTick.
        var usageProcess = new ObservedProcessBuilder().WithProject(BuildId, StatementCount).Build();
        var usageMessage = new ObservationUsage { TraceEventCount = TraceHitsPerTick, TraceEventLimit = TraceHitsPerTick, CycleIntervalNanos = 100_000_000 };
        const int usageIterations = 500;
        var bestUsageNsPerOp = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < usageIterations; i++)
            {
                usageProcess.RecordUsage(TickUsageConverter.Convert(usageProcess, ++tick, baseTime, usageMessage, hits));
            }

            stopwatch.Stop();
            bestUsageNsPerOp = Math.Min(bestUsageNsPerOp, stopwatch.Elapsed.TotalNanoseconds / usageIterations);
        }

        const int captureIterations = 10;
        var bestCaptureMs = double.MaxValue;
        for (var i = 0; i < captureIterations; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            var history = recorder.Capture();
            stopwatch.Stop();
            Assert.True(history.TraceTickRecords.Count > 0);
            bestCaptureMs = Math.Min(bestCaptureMs, stopwatch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine(
            $"FlightRecorder RecordTraceTick (steady-state, {TraceHitsPerTick} hits/tick × {VariablesPerHit} vars, eviction by {traceMemoryLimitBytes / (1024 * 1024)}MB limit): {bestRecordNsPerOp:F0} ns/op");
        Console.WriteLine(
            $"Observation Usage per tick ({TraceHitsPerTick} hits/tick × {VariablesPerHit} vars, {TraceHitsPerTick} statements): {bestUsageNsPerOp:F0} ns/op");
        Assert.True(bestUsageNsPerOp < 1_000_000, $"Usage per tick took {bestUsageNsPerOp:F0} ns/op (>= 1ms)");
        Console.WriteLine(
            $"FlightRecorder Trace Tick Record: {bytesPerRecord:N0} bytes/record (estimated) → {recorder.TraceCount} ticks retained under the limit");
        Console.WriteLine($"FlightRecorder Capture (both layers): {bestCaptureMs:F3} ms");

        // Order-of-magnitude guard: RecordTraceTick is under 1/100 of the tick interval (100ms) (including the estimate for 4,096 hits), and Capture is under 100ms as a one-time operation.
        Assert.True(bestRecordNsPerOp < 1_000_000, $"RecordTraceTick took {bestRecordNsPerOp:F0} ns/op (>= 1ms)");
        Assert.True(bestCaptureMs < 100, $"Capture took {bestCaptureMs:F3} ms (>= 100ms)");
    }

    /// <summary>A simple measurement of seeking backward (the observation snapshot at tick T). Shows no checkpoints (folding everything from the Baseline) and the default interval (300 ticks) side by side, and also outputs the amount allocated for checkpoints.</summary>
    /// <remarks>The worst case, making snapshots at T near the middle and at the end of a full window (3,000 ticks) where both layers are recorded every tick.</remarks>
    [Fact(Explicit = true)]
    public void CaptureSnapshot_ShouldStayWithinTimeGuard_WithAndWithoutCheckpoints()
    {
        var words = BuildDiffWords();
        var hits = BuildTraceHits();
        var baseTime = DateTimeOffset.UtcNow;

        foreach (var interval in new[] { 0, 300 })
        {
            var recorder = new ProjectFlightRecorder(
                StatementCount,
                new FlightRecorderRetention(RingTicks, MemoryLimitBytes: 64L * 1024 * 1024, TraceMemoryLimitBytes: 64L * 1024 * 1024, CheckpointIntervalTicks: interval));
            ulong tick = 0;
            for (var i = 0; i < RingTicks + 100; i++)
            {
                ++tick;
                recorder.Record(words, tick, baseTime);
                recorder.RecordTraceTick(tick, baseTime, hits, []);
            }

            var oldest = recorder.Capture().Diffs[0].TickSeq;
            var targets = new[] { oldest + (ulong)RingTicks / 2, tick - 1, oldest + 150 };
            foreach (var target in targets)
            {
                var bestMs = double.MaxValue;
                for (var i = 0; i < 5; i++)
                {
                    var stopwatch = Stopwatch.StartNew();
                    var snapshot = recorder.CaptureSnapshot(target);
                    stopwatch.Stop();
                    Assert.NotNull(snapshot);
                    bestMs = Math.Min(bestMs, stopwatch.Elapsed.TotalMilliseconds);
                }

                Console.WriteLine(
                    $"FlightRecorder CaptureSnapshot (checkpoint interval {interval}, T = oldest + {target - oldest} of {RingTicks}, {StatementCount} statements / {HitsPerTick} hits/tick / {TraceHitsPerTick} trace hits/tick): {bestMs:F3} ms");

                // Order-of-magnitude guard: a seek is under 100ms as an interactive operation. No checkpoints (interval 0) is the worst case, folding again from the start of the window,
                // and 100ms, just above the measured values (87 ms on the host, 113 ms on the development VM), would turn red by differences in environment, so it is set at 200ms to detect changes.
                var guardMs = interval == 0 ? 200 : 100;
                Assert.True(bestMs < guardMs, $"CaptureSnapshot took {bestMs:F3} ms (>= {guardMs}ms)");
            }

            Console.WriteLine(
                $"FlightRecorder checkpoints (interval {interval}): {recorder.CheckpointCount} × ≈{(recorder.CheckpointCount == 0 ? 0 : recorder.CheckpointBytes / recorder.CheckpointCount):N0} bytes = {recorder.CheckpointBytes:N0} bytes");
        }
    }

    private static TraceHitEntry[] BuildTraceHits()
    {
        var hits = new TraceHitEntry[TraceHitsPerTick];
        for (var i = 0; i < hits.Length; i++)
        {
            var variables = new VariableNode[VariablesPerHit];
            for (var v = 0; v < variables.Length; v++)
            {
                variables[v] = new VariableNode($"local{v}", "System.Int32", (i * 31 + v).ToString(), VariableKind.Primitive, []);
            }

            hits[i] = new TraceHitEntry(BuildId, StatementId: i % StatementCount, ThreadId: 1, DateTimeOffset.UnixEpoch, variables);
        }

        return hits;
    }

    /// <summary>A simple measurement of opening a Recording (read codec: parse + transpose + replay to restore + building checkpoints). Measured with an in-memory store to exclude disk I/O.</summary>
    /// <remarks>The worst case: Layer 1 is a full window (3,000 ticks × 500 hits/tick), and Layer 2 is equivalent to the steady retention at the 64MB limit (the last 25 ticks × 4,096 hits × 5 variables).</remarks>
    [Fact(Explicit = true)]
    public async Task OpenRecording_ShouldStayWithinTimeGuard()
    {
        const int traceTicks = 25;
        var options = new DebuggerHostOptions { RtdRootPath = "C:/rtd-open-bench-root", FlightRecorderRingTicks = RingTicks };
        var repository = new ProcessRepository();
        var runId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
        new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(runId)
            .WithStartTime(DateTimeOffset.UtcNow)
            .WithProject(
                BuildLargeMap(),
                flightRecorderRetention: new FlightRecorderRetention(RingTicks, MemoryLimitBytes: 64L * 1024 * 1024, TraceMemoryLimitBytes: 64L * 1024 * 1024, CheckpointIntervalTicks: 0))
            .RegisterTo(repository);
        var project = repository.GetProjects(runId).Single();

        var words = BuildDiffWords();
        var hits = BuildTraceHits();
        var baseTime = DateTimeOffset.UtcNow;
        ulong tick = 0;
        for (var i = 0; i < RingTicks + 100; i++)
        {
            ++tick;
            project.RecordActivityDiff(words, tick, baseTime.AddMilliseconds(100.0 * i));
            if (i >= RingTicks + 100 - traceTicks)
            {
                project.RecordTraceTick(tick, baseTime.AddMilliseconds(100.0 * i), hits, [], held: null);
            }
        }

        var store = new FakeRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var freezeService = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            TimeProvider.System);
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);
        var recordingId = Path.GetFileName(recordingDirectory!);
        var timelineBytes = store.Written.Single(pair => pair.Key.EndsWith("execution-timeline.jsonl", StringComparison.Ordinal)).Value.Length;
        var traceLogBytes = store.Written.Single(pair => pair.Key.EndsWith("trace-log.jsonl", StringComparison.Ordinal)).Value.Length;

        var readService = new RecordingReadService(NullLogger<RecordingReadService>.Instance, options, store, ObservationServiceFactory.CreateScreenshotStore());

        var bestOpenMs = double.MaxValue;
        long allocatedBytes = 0;
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var stopwatch = Stopwatch.StartNew();
            var lease = await readService.OpenRecordingAsync(recordingId, TestContext.Current.CancellationToken);
            stopwatch.Stop();
            allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - before;
            bestOpenMs = Math.Min(bestOpenMs, stopwatch.Elapsed.TotalMilliseconds);

            // The same Recording shares its load, so unless the lease is returned, the second and later opens return the loaded copy at once and the time to open cannot be measured.
            // Open succeeds even if it skips a project without restoring it, so this also confirms that it was restored (does not measure the speed of skipping).
            Assert.NotNull(lease);
            Assert.True(
                readService.GetRecordingProject(recordingId, runId, project.BuildId)?.Status == RecordingProjectReadStatus.Restored,
                "Recording project was not restored: " + readService.GetRecordingProject(recordingId, runId, project.BuildId)?.Status);
            lease!.Dispose();
        }

        Console.WriteLine(
            $"RecordingReadService Open ({StatementCount} statements, Layer1 {RingTicks} ticks × {HitsPerTick} hits, Layer2 {traceTicks} ticks × {TraceHitsPerTick} hits × {VariablesPerHit} vars): {bestOpenMs:F1} ms");
        Console.WriteLine(
            $"RecordingReadService Open allocation: {allocatedBytes / (1024.0 * 1024.0):F1} MB (timeline {timelineBytes / (1024.0 * 1024.0):F1} MB, trace-log {traceLogBytes / (1024.0 * 1024.0):F1} MB as text)");

        // Order-of-magnitude guard: opening is under 10 seconds as a one-time interactive operation.
        Assert.True(bestOpenMs < 10_000, $"OpenRecording took {bestOpenMs:F1} ms (>= 10s)");
    }

    private static ProjectInstrumentationMap BuildLargeMap()
    {
        var statements = new List<StatementMapping>(StatementCount);
        for (var i = 0; i < StatementCount; i++)
        {
            statements.Add(InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: i + 1));
        }

        return InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("App\\Big.cs", [InstrumentationMapFactory.Method("Big.Run")])],
            statements: statements);
    }

    private static int[] BuildDiffWords()
    {
        var words = new int[(StatementCount + 31) / 32];
        // Spreads 500 hits over the whole range at equal intervals (gives the enumeration cost of folding a realistic density).
        for (var i = 0; i < HitsPerTick; i++)
        {
            var statementId = i * (StatementCount / HitsPerTick);
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        return words;
    }
}

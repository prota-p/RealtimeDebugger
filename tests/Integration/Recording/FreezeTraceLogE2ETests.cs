using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using System.Text.Json;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>Freezes the TraceHits of a real debuggee, and confirms that `trace-log.jsonl` of the Recording is written from the Layer 2 ring of the Flight Recorder (including the hits of the tick just before the Freeze, with no loss at the tail).</summary>
/// <remarks>Freeze needs RtdRootPath, so this starts its own DebuggerHost with a temporary root instead of the shared fixture (the server port is serialized by the collection).</remarks>
[Collection(DebuggeeIntegrationCollections.B)]
[Trait("Category", "Integration")]
public sealed class FreezeTraceLogE2ETests : IDisposable
{
    private const int RequiredDistinctTicks = 2;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-freeze-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        // To read the Recording locally, keep the temporary root with RTD_KEEP_E2E_ROOT=1.
        if (Environment.GetEnvironmentVariable("RTD_KEEP_E2E_ROOT") == "1")
        {
            return;
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A failure to clean up the temporary directory does not affect the test result.
        }
    }

    /// <summary>When a finite WaitPoint is placed on a statement without a Tracepoint, a `waitEnd` row remains in the Recording even without a hit row.</summary>
    [Fact]
    public async Task Freeze_ShouldWriteWaitedRows_ForFiniteWaitPointWithoutTracepoint()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, payloadTraceHit) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(host, handle, callback);

        // Remove all the rows that record (the Tracepoint rows), and place a row with only a finite wait on the payload statement (no hit rows appear from then on).
        var replaced = await host.PutObservationSetAsync(
            Default(Unanchored(observedProject.ProjectStableKey, payloadTraceHit.StatementId) with { Trace = null, Wait = TimeSpan.FromMilliseconds(30) }),
            ct);
        Assert.True(replaced.IsAccepted);

        // Wait by the Applied Report until the replaced revision has taken effect, then send trace only once
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(host, observedProcess, replaced.Revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        await TestWait.UntilAsync(
            () => callback.WaitEvents.Any(e => e is WaitEndEntry && e.StatementId == payloadTraceHit.StatementId),
            "wait end event for the finite WaitPoint received",
            ct);

        var recordingDirectory = (await host.FreezeAsync(note: "finite wait without tracepoint", ct))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);

        var projectRelativePath = observedProject.ProjectStableKey.Replace('/', Path.DirectorySeparatorChar);
        var traceLogPath = Assert.Single(
            Directory.GetFiles(recordingDirectory, "trace-log.jsonl", SearchOption.AllDirectories),
            path => path.Contains(Path.DirectorySeparatorChar + projectRelativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var lines = JsonLines.Parse(await File.ReadAllTextAsync(traceLogPath, ct));

        var waitedLines = lines.Where(line =>
            line.TryGetProperty("type", out var type) && type.GetString() == "waitEnd"
            && line.GetProperty("stmtId").GetInt32() == payloadTraceHit.StatementId).ToList();
        // trace was sent only once, so the wait also ends once
        var waited = Assert.Single(waitedLines);
        Assert.InRange(waited.GetProperty("waitedMs").GetInt32(), 1, 5_000);
        Assert.Equal("elapsed", waited.GetProperty("reason").GetString());
        Assert.True(waited.GetProperty("at").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);
        Assert.True(waited.GetProperty("thread").GetInt32() > 0);

        // There are no hit rows from the tick of the wait end row on (there is no Tracepoint, so no hits appear and only the facts of the wait remain).
        var firstWaitedTick = waitedLines.Min(line => line.GetProperty("tick").GetUInt64());
        Assert.DoesNotContain(lines, line =>
            !line.TryGetProperty("type", out _)
            && line.GetProperty("stmtId").GetInt32() == payloadTraceHit.StatementId
            && line.GetProperty("tick").GetUInt64() >= firstWaitedTick);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    [Fact]
    public async Task Freeze_ShouldWriteTraceLogFromRing_IncludingHitsOfTheTickJustBeforeFreeze()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, _) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(host, handle, callback);

        using var traceCommandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var traceCommandTask = DebuggeeLifecycleHelper.SendTraceCommandsUntilCancelledAsync(handle, traceCommandCts.Token);
        try
        {
            await TestWait.UntilAsync(
                () => callback.TraceHits.Select(hit => hit.TickSeq).Distinct().Count(),
                distinctTicks => distinctTicks >= RequiredDistinctTicks,
                $"TraceHits spanning {RequiredDistinctTicks} distinct ticks received",
                ct);
        }
        finally
        {
            await traceCommandCts.CancelAsync();
            await traceCommandTask;
        }

        // Note the last tick the callback saw, then Freeze immediately (the rows come from the ring, so the append delay of the session file does not drop the rows of this tick).
        var liveHits = callback.TraceHits.Where(hit => hit.BuildId == observedProject.BuildId).ToList();
        var lastLiveTick = liveHits.Max(hit => hit.TickSeq);
        var recordingDirectory = (await host.FreezeAsync(note: "layer 2 from ring", ct))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);

        // A debuggee can have multiple projects (WorkloadApp and referenced libraries), so select the trace-log in the folder of the observed project.
        var projectRelativePath = observedProject.ProjectStableKey.Replace('/', Path.DirectorySeparatorChar);
        var traceLogPath = Assert.Single(
            Directory.GetFiles(recordingDirectory, "trace-log.jsonl", SearchOption.AllDirectories),
            path => path.Contains(Path.DirectorySeparatorChar + projectRelativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var lines = JsonLines.Parse(await File.ReadAllTextAsync(traceLogPath, ct));

        // meta: the range of the Recording reaches the last live tick, and there is no Layer 2 loss (gaps).
        var meta = lines[0];
        Assert.Equal("meta", meta.GetProperty("type").GetString());
        Assert.Equal(observedProcess.RunId, meta.GetProperty("runId").GetGuid());
        Assert.Equal(observedProject.ProjectStableKey, meta.GetProperty("project").GetString());
        var tickRange = meta.GetProperty("tickRange").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray();
        Assert.True(tickRange[1] >= lastLiveTick, $"tickRange end {tickRange[1]} < last live tick {lastLiveTick}");
        Assert.Empty(meta.GetProperty("gaps").EnumerateArray());

        // The hits of the tick just before the Freeze remain with the same set of statements as the callback.
        var hitRows = lines.Skip(1).Where(line => !line.TryGetProperty("type", out _)).ToList();
        var lastTickRows = hitRows.Where(row => row.GetProperty("tick").GetUInt64() == lastLiveTick).ToList();
        Assert.Equal(
            liveHits.Where(hit => hit.TickSeq == lastLiveTick).Select(hit => hit.StatementId).OrderBy(id => id),
            lastTickRows.Select(row => row.GetProperty("stmtId").GetInt32()).OrderBy(id => id));

        // The rows have their location resolved (file / line / method), in the same form as the trace-log of the session.
        var row = lastTickRows[0];
        Assert.False(string.IsNullOrEmpty(row.GetProperty("file").GetString()));
        Assert.True(row.GetProperty("line").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Array, row.GetProperty("locals").ValueKind);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }
}

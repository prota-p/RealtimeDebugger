using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>Checks that the TraceHits of a real debuggee are put in the Layer 2 ring of the Flight Recorder, and can be read in tick order from the reader of `DebuggerHost` (run id + BuildId + tick range).</summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class TraceTickHistoryE2ETests : DebuggerIntegrationTestBase
{
    private const int RequiredDistinctTicks = 3;

    [Fact]
    public async Task CaptureTraceTickHistory_ShouldReturnLiveTraceHits_InTickOrder_MatchingTheTickCallback()
    {
        var ct = TestContext.Current.CancellationToken;
        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, _) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(Fixture.Client, handle, callback);

        // Collect hits across multiple ticks (one trace command may fit in the same tick, so send until there are 3 distinct ticks).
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

        var liveHits = callback.TraceHits.Where(hit => hit.BuildId == observedProject.BuildId).ToList();
        var fromTickSeq = liveHits.Min(hit => hit.TickSeq);
        var toTickSeq = liveHits.Max(hit => hit.TickSeq);

        var history = Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, observedProject.BuildId, fromTickSeq, toTickSeq);

        Assert.NotNull(history);
        Assert.False(history.IsHeadTruncated);
        Assert.False(history.IsTailPending);

        // The same hits (tick × statement) as the callback received can be read in tick order, in the same number.
        var recordTicks = history.Records.Select(record => record.TickSeq).ToList();
        Assert.Equal(recordTicks.OrderBy(tick => tick), recordTicks);
        var expected = liveHits.Select(hit => (hit.TickSeq, hit.StatementId)).OrderBy(pair => pair).ToList();
        var actual = history.Records
            .SelectMany(record => record.Hits().Select(hit => (record.TickSeq, hit.StatementId)))
            .OrderBy(pair => pair)
            .ToList();
        Assert.Equal(expected, actual);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }
}

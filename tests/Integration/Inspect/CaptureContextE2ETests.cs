using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Inspect;

/// <summary>
/// Verifies Inspect through the Capture Context end to end with a thread-affine debuggee (MessagePumpApp).
/// </summary>
/// <remarks>
/// Pins evaluation on the Capture Context, EvaluationTimedOut → natural recovery, and EvaluationBusy, all the way through to the debugger public API.
/// A console debuggee has no SynchronizationContext and cannot cause these,
/// so using a thread-affine debuggee is a precondition of this test.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.A)]
[Trait("Category", "Integration")]
public sealed class CaptureContextE2ETests : DebuggerIntegrationTestBase
{
    [Fact]
    public async Task InspectTraceValueAsync_ShouldEvaluateOnCaptureContextThread()
    {
        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.MessagePumpAppProjectPath);
        var (observedProcess, _, payloadTraceHit) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(
            Fixture.Client, handle, callback, TestConstants.MessagePumpAppProjectName);

        var pumpThreadId = await InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.PumpThreadId");
        Assert.Equal(InspectResponseStatus.Success, pumpThreadId.Status);
        Assert.NotNull(pumpThreadId.Result);

        var evaluationThreadId = await InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.EvaluationThreadId");
        Assert.Equal(InspectResponseStatus.Success, evaluationThreadId.Status);
        Assert.NotNull(evaluationThreadId.Result);

        // The getter of EvaluationThreadId returns the id of "the thread that ran the evaluation". That it matches the PumpThreadId
        // recorded at capture time (the pump thread) = proof that Inspect was evaluated on the Capture Context (pump).
        // The debuggee is a separate process, so it cannot match by chance through evaluation on a debugger-side thread
        Assert.Equal(
            int.Parse(pumpThreadId.Result!.Summary),
            int.Parse(evaluationThreadId.Result!.Summary));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    [Fact]
    public async Task InspectTraceValueAsync_ShouldTimeOutAndRecoverWithoutDeferredExecution_WhenPumpThreadIsBlocked()
    {
        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.MessagePumpAppProjectPath);
        var (observedProcess, _, payloadTraceHit) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(
            Fixture.Client, handle, callback, TestConstants.MessagePumpAppProjectName);

        // SideEffectCount is a getter that "returns the current value and then increments". Takes the baseline for the later expected values
        // (inspecting payload itself would read SideEffectCount through the depth 1 expansion,
        // so this test always inspects the property directly)
        var baseline = await InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.SideEffectCount");
        Assert.Equal(InspectResponseStatus.Success, baseline.Status);
        var baselineCount = int.Parse(baseline.Result!.Summary);

        // The pump stays blocked until the signal sent below after the reply is received. The block length is not decided by time,
        // so this does not rely on the difference from the evaluation start limit (1 second) (however many seconds the reply takes on a slow machine, the pump stays blocked)
        await handle.SendLineAsync(TestConstants.DebugeeCommands.BlockUntilReleased);
        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.BlockStarted, ct: TestContext.Current.CancellationToken);

        // After BlockStarted is shown, the pump is running the block command, so an evaluation callback
        // posted later cannot start until the signal arrives (a deterministic order without a race)
        var timedOut = await InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.SideEffectCount");
        Assert.Equal(InspectResponseStatus.EvaluationTimedOut, timedOut.Status);
        Assert.Null(timedOut.Result);

        // The timeout returns without waiting for the block to be released. In a regression (returning the timeout after the block is released and the pump runs),
        // the reply either does not come, or comes after the block is released at the limit of the block length without a signal (60 seconds). The latter is told apart here
        var (outputAtTimeout, _) = await handle.CaptureAsync();
        Assert.DoesNotContain(TestConstants.DebugeeOutput.BlockCompleted, outputAtTimeout);

        await handle.SendLineAsync(TestConstants.DebugeeCommands.Release);
        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.BlockCompleted, ct: TestContext.Current.CancellationToken);

        // Natural recovery + no deferred execution: after the block is released, the pump first takes the cancelled callback. If that
        // ran user code (the getter), the result would be baseline + 2. baseline + 1 =
        // proof that "the getter ran only once, for the baseline" (the timed-out evaluation was not executed later)
        var recovered = await InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.SideEffectCount");
        Assert.Equal(InspectResponseStatus.Success, recovered.Status);
        Assert.Equal(baselineCount + 1, int.Parse(recovered.Result!.Summary));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    [Fact]
    public async Task InspectTraceValueAsync_ShouldReturnEvaluationBusy_WhenConcurrentRequestsExceedAdmissionSlots()
    {
        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.MessagePumpAppProjectPath);
        var (observedProcess, _, payloadTraceHit) = await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(
            Fixture.Client, handle, callback, TestConstants.MessagePumpAppProjectName);

        // The pump stays blocked until the signal sent below after all 5 replies are received (does not rely on the difference between the block length and the start limit)
        await handle.SendLineAsync(TestConstants.DebugeeCommands.BlockUntilReleased);
        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.BlockStarted, ct: TestContext.Current.CancellationToken);

        // Depends on the InspectEvaluationOptions defaults (MaxConcurrentEvaluations = 4 / start timeout 1 second):
        // the receive loop processes admission synchronously, so the first 4 take the execution slots (the slots are not
        // released until the timeout of about 1 second), and the 5th becomes EvaluationBusy immediately without entering a wait queue. The 5 arrive
        // back to back within milliseconds on localhost, so a race where a slot is released first practically does not happen
        var responses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => InspectPayloadAsync(observedProcess, payloadTraceHit, "payload.PumpThreadId")));

        // Once, on a slow machine, 0 requests were rejected as busy (no contention). The list of replies tells whether the 5 did not arrive at the same time or a slot was freed first
        var statuses = string.Join(", ", responses.Select(r => r.Status));
        Assert.True(responses.Count(r => r.Status == InspectResponseStatus.EvaluationBusy) == 1, $"expected 1 busy and 4 timed out: {statuses}");
        Assert.True(responses.Count(r => r.Status == InspectResponseStatus.EvaluationTimedOut) == 4, $"expected 1 busy and 4 timed out: {statuses}");

        await handle.SendLineAsync(TestConstants.DebugeeCommands.Release);
        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.BlockCompleted, ct: TestContext.Current.CancellationToken);
        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    private Task<InspectResponse> InspectPayloadAsync(
        ObservedProcess observedProcess,
        RecordedTraceHit payloadTraceHit,
        string expression)
        => Fixture.Client.InspectTraceValueAsync(
            observedProcess.RunId,
            payloadTraceHit.BuildId,
            payloadTraceHit.StatementId,
            expression,
            cancellationToken: TestContext.Current.CancellationToken);
}

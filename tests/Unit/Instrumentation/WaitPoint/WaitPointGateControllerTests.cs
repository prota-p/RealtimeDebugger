using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using RealtimeDebugger.Tests.Unit.Support;
using System.Diagnostics;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.WaitPoint;

/// <summary>
/// Verifies the concurrency of the release gate. Deterministically pins down that no new wait starts on an old generation, that a configuration change / disconnect / shutdown releases all waiters,
/// and that resending the same configuration does not wake waiters.
/// </summary>
/// <remarks>
/// The start of waiting is always confirmed by the start of a wait in <see cref="WaitEventCollector"/> before releasing
/// (a negative check by timeout alone cannot tell "still waiting" from "has not started waiting yet").
/// </remarks>
public sealed class WaitPointGateControllerTests
{
    // The window of the negative check (that it is "not released"). In an implementation that releases by mistake the waiter completes at once, so this length catches it.
    // A short window may miss a case, but it does not turn a correct implementation red.
    private static readonly TimeSpan StillWaitingProbe = TimeSpan.FromMilliseconds(150);

    // The measured time of a finite wait is checked as a band. The lower bound is half the configured value, a margin larger by an order of magnitude than the OS timer tick (about 15 ms)
    // (a lower bound close to the configured value fails just by waking a few ms early because of the tick). It still catches "did not wait" and "waited only a few ms by mixing up units".
    // The upper bound is a value not reached even when delayed by load, and catches only that it stayed held.
    private const long FiniteWaitUpperBoundMilliseconds = 5_000;

    [Fact]
    public void FiniteWait_ShouldElapseApproximatelyConfiguredDuration()
    {
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(new TraceEventBuffer());
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, 100)]);

        var stopwatch = Stopwatch.StartNew();
        controller.Wait(projectState, 3);
        stopwatch.Stop();

        AssertWithinFiniteWaitBand(stopwatch.ElapsedMilliseconds, configuredMilliseconds: 100);
    }

    [Fact]
    public void Wait_ShouldReturnImmediately_WhenEntryWasRemovedAfterDecision()
    {
        // Even if the decision at Emit has a wait, waiting does not start if the configuration has been removed by the time of ApplyWaitPoint
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(new TraceEventBuffer());
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        controller.ApplySnapshot(projectState, []);

        var stopwatch = Stopwatch.StartNew();
        controller.Wait(projectState, 3);
        stopwatch.Stop();

        Assert.True(stopwatch.ElapsedMilliseconds < 1_000, $"Stale decision must not wait but elapsed {stopwatch.ElapsedMilliseconds}ms.");
    }

    [Fact]
    [Trait("Spec", "Spec.WaitPoint.FailOpen")]
    public async Task InfiniteGate_ShouldBlock_AndReleaseAllWaiters_WhenEntryRemoved()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);

        var waiters = new[]
        {
            BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct),
            BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct),
            BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct),
        };

        // Release after observing the start of the wait of all 3 waiters (1 does not guarantee that the other 2 have entered the gate)
        events.WaitForStarts(3);

        controller.ApplySnapshot(projectState, []);

        await AssertReleasedAsync(Task.WhenAll(waiters), ct, "All waiters should be released when the entry is removed.");
    }

    [Fact]
    public async Task IdenticalResend_ShouldKeepWaiters_AndChangedValueShouldRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);

        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        // Resending the same content (imitates a full resend caused by editing an unrelated entry) does not wake the waiter
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        await AssertStillWaitingAsync(waiter, ct, "Identical resend must not release the waiter.");

        // An entry whose content changed opens the old gate (the new value applies to threads that arrive afterwards)
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, 100)]);
        await AssertReleasedAsync(waiter, ct, "Changing the wait value must release old waiters.");
    }

    [Fact]
    public async Task ReleaseAll_ShouldReleaseWaiters_AndAllowReapply()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        // Equivalent to a Debugger disconnect: all waiters are released + the set of gates becomes empty, and later Waits pass through at once
        controller.ReleaseAll();
        await AssertReleasedAsync(waiter, ct, "ReleaseAll must release all waiters.");

        var stopwatch = Stopwatch.StartNew();
        controller.Wait(projectState, 3);
        stopwatch.Stop();
        Assert.True(stopwatch.ElapsedMilliseconds < 1_000, "Wait must pass through while gates are cleared.");

        // Reconfiguring after a reconnect is accepted (it is not stopped permanently)
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var newWaiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        controller.ApplySnapshot(projectState, []);
        await AssertReleasedAsync(newWaiter, ct, "Reapplied gate must release its waiters when the entry is removed.");
    }

    [Fact]
    [Trait("Spec", "Spec.WaitPoint.FailOpen")]
    public async Task Dispose_ShouldReleaseWaiters_AndIgnoreLaterApplies()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        // Equivalent to shutdown: all waiters are released + later applies and waits are not accepted
        controller.Dispose();
        await AssertReleasedAsync(waiter, ct, "Dispose must release all waiters.");

        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var stopwatch = Stopwatch.StartNew();
        controller.Wait(projectState, 3);
        stopwatch.Stop();
        Assert.True(stopwatch.ElapsedMilliseconds < 1_000, "Wait must not block after Dispose.");
    }

    [Fact]
    public void OrchestratorApplyWaitPoint_ShouldWaitOnConfiguredGate()
    {
        var controller = DebuggeeRuntimeGraphFactory.CreateGateController(new TraceEventBuffer());
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, new TraceEventBuffer(), controller);

        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, 100)]);
        projectState.ApplyWaitPointSnapshot([new WaitPointRuntimeEntry(3, 100)]);

        var decision = orchestrator.RecordStatementObservation(3, runtimeInstance);
        Assert.Equal(100, decision.WaitMilliseconds);

        var stopwatch = Stopwatch.StartNew();
        orchestrator.ApplyWaitPoint(3, runtimeInstance);
        stopwatch.Stop();
        AssertWithinFiniteWaitBand(stopwatch.ElapsedMilliseconds, configuredMilliseconds: 100);
    }

    [Fact]
    public async Task ChannelDisconnect_ShouldReleaseWaiters_AndClearWaitPointSettings()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, new TraceEventBuffer(), controller);

        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        projectState.ApplyWaitPointSnapshot([new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var waiter = BlockingWaiter.Start(() => orchestrator.ApplyWaitPoint(3, runtimeInstance), ct);
        events.WaitForStart();

        // Fail-open on a Debugger disconnect: all waiters are released + the configuration also falls to empty, and later decisions have no wait
        orchestrator.OnObservationChannelDisconnected();

        await AssertReleasedAsync(waiter, ct, "Disconnect must release all waiters.");
        Assert.Equal(0, orchestrator.RecordStatementObservation(3, runtimeInstance).WaitMilliseconds);
    }

    [Fact]
    public async Task ControlMessageHandler_ShouldApplyAndReleaseThroughReceivePath()
    {
        // Goes through apply → wait → removal by an empty snapshot on the receive path itself (message → converter → gate application + Domain configuration)
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var handler = DebuggeeRuntimeGraphFactory.CreateControlMessageHandler(
            repository, DebuggeeRuntimeGraphFactory.CreateExpressionCompiler(), controller);

        await handler.HandleAsync(CreateMessage(projectState, new RealtimeDebugger.Protocol.Messages.WaitPointEntry
        {
            StatementId = 3,
            WaitMs = 0,
            Infinite = true,
        }));

        Assert.Equal(Timeout.Infinite, projectState.GetWaitPointMilliseconds(3));
        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        await handler.HandleAsync(CreateMessage(projectState));

        await AssertReleasedAsync(waiter, ct, "Empty snapshot must release all waiters.");
        Assert.Equal(0, projectState.GetWaitPointMilliseconds(3));
    }

    [Fact]
    public async Task InfiniteGate_ShouldEmitStartAndEndEvents_WithResumeCause()
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);

        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        var start = events.WaitForStart();

        controller.ApplySnapshot(projectState, []);
        await AssertReleasedAsync(waiter, ct, "Removing the entry must release the waiter.");

        Assert.Equal((3, Timeout.Infinite), (start.StatementId, start.LimitMilliseconds));
        var end = Assert.Single(events.DrainEnds());
        Assert.Equal(WaitEndCause.Resume, end.EndCause);
        Assert.Equal(start.ThreadId, end.ThreadId);
        Assert.True(end.Seq > start.Seq, "The end must come after the start in the run-wide order.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailOpenRelease_ShouldCarryCause(bool viaDispose)
    {
        var ct = TestContext.Current.CancellationToken;
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);
        events.WaitForStart();

        if (viaDispose)
        {
            controller.Dispose();
        }
        else
        {
            controller.ReleaseAll();
        }

        await AssertReleasedAsync(waiter, ct, "Fail-open release must release all waiters.");
        var end = Assert.Single(events.DrainEnds());
        Assert.Equal(viaDispose ? WaitEndCause.Shutdown : WaitEndCause.Disconnect, end.EndCause);
    }

    [Fact]
    public void FiniteWait_ShouldEmitStartAndEnd_WithLimitElapsedCauseAndMeasuredMilliseconds()
    {
        // A finite wait also has 2 events, a start and an end, the same as an infinite one. The ms is measured, and the times are the monotonic clock value of each.
        var eventBuffer = new TraceEventBuffer();
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, 50)]);

        var before = Stopwatch.GetTimestamp();
        controller.Wait(projectState, 3);
        var after = Stopwatch.GetTimestamp();

        var records = eventBuffer.DrainAll().Records;
        Assert.Equal([TraceEventKind.WaitStart, TraceEventKind.WaitEnd], records.Select(record => record.Kind));
        var (start, end) = (records[0], records[1]);
        Assert.Equal((projectState.BuildId, 3, Environment.CurrentManagedThreadId, 50), (start.BuildId, start.StatementId, start.ThreadId, start.LimitMilliseconds));
        Assert.Equal((WaitEndCause.Elapsed, 50), (end.EndCause, end.LimitMilliseconds));
        AssertWithinFiniteWaitBand(end.WaitedMilliseconds, configuredMilliseconds: 50);
        Assert.InRange(start.MonotonicTimestamp, before, end.MonotonicTimestamp);
        Assert.InRange(end.MonotonicTimestamp, start.MonotonicTimestamp, after);
    }

    [Fact]
    public void FiniteWait_ShouldEndWithResume_AndShorterElapsed_WhenEntryIsRemovedDuringWait()
    {
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, 10_000)]);

        var waiter = new Thread(() => controller.Wait(projectState, 3)) { IsBackground = true };
        waiter.Start();

        // If the removal arrives before the start, the wait itself does not happen, and "returns early by removal" cannot be seen. The start is confirmed by the start event.
        events.WaitForStart();
        controller.ApplySnapshot(projectState, []);
        Assert.True(waiter.Join(UnitTimeouts.Hang), "Removing the entry must release the finite waiter.");

        // Even when it ends by being released, the end event has the limit of the finite wait (which kind of wait ended cannot be determined from the reason).
        var end = Assert.Single(events.DrainEnds());
        Assert.Equal((WaitEndCause.Resume, 10_000), (end.EndCause, end.LimitMilliseconds));
        Assert.InRange(end.WaitedMilliseconds, 0, 9_999);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(Timeout.Infinite)]
    public void Wait_ShouldListTheThreadAsStopped_AndAcceptInspect_WhileWaiting(int waitMilliseconds)
    {
        // The same for finite and infinite: while waiting, the thread is on the held list and has an endpoint for Inspect. Both disappear when it leaves.
        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        var stoppedThreads = new StoppedThreadRegistry();
        var endpoints = new WaitPointInspectEndpointRegistry();
        using var controller = new WaitPointGateController(eventBuffer, stoppedThreads, endpoints);
        var projectState = CreateProjectState();
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, waitMilliseconds)]);
        var waiterThreadId = 0;
        var waiter = new Thread(() =>
        {
            waiterThreadId = Environment.CurrentManagedThreadId;
            controller.Wait(projectState, 3);
        })
        { IsBackground = true };
        waiter.Start();

        var start = events.WaitForStart();
        var stopped = Assert.Single(stoppedThreads.Snapshot().Threads);
        Assert.Equal((3, start.ThreadId, waitMilliseconds, start.Seq), (stopped.StatementId, stopped.ThreadId, stopped.LimitMilliseconds, stopped.StartSeq));
        Assert.True(SpinWait.SpinUntil(() => endpoints.TryGet(start.ThreadId, out _), UnitTimeouts.Hang), "The waiting thread must accept Inspect.");

        controller.ApplySnapshot(projectState, []);
        Assert.True(waiter.Join(UnitTimeouts.Hang), "Removing the entry must release the waiter.");
        Assert.Equal(waiterThreadId, start.ThreadId);
        Assert.Empty(stoppedThreads.Snapshot().Threads);
        Assert.False(endpoints.TryGet(start.ThreadId, out _));
    }

    /// <summary>Confirms that the waiter was released. Reports a timeout as a failure with a reason, not as an exception.</summary>
    private static async Task AssertReleasedAsync(Task waiter, CancellationToken ct, string because)
    {
        var completed = await Task.WhenAny(waiter, Task.Delay(UnitTimeouts.Hang, ct));
        Assert.True(ReferenceEquals(completed, waiter), because);
        await waiter;
    }

    private static void AssertWithinFiniteWaitBand(long elapsedMilliseconds, long configuredMilliseconds)
        => Assert.InRange(elapsedMilliseconds, configuredMilliseconds / 2, FiniteWaitUpperBoundMilliseconds);

    /// <summary>Confirms that the waiter has not been released. Meaningful only in a stretch where the start of waiting has been confirmed by the start of a wait.</summary>
    private static async Task AssertStillWaitingAsync(Task waiter, CancellationToken ct, string because)
    {
        var completed = await Task.WhenAny(waiter, Task.Delay(StillWaitingProbe, ct));
        Assert.False(ReferenceEquals(completed, waiter), because);
    }

    private static RealtimeDebugger.Protocol.Messages.ObservationConfigurationMessage CreateMessage(
        ProjectRuntimeState projectState,
        params RealtimeDebugger.Protocol.Messages.WaitPointEntry[] entries)
    {
        var snapshot = new RealtimeDebugger.Protocol.Messages.ProjectObservationConfigurationSnapshot { BuildIdGuid = projectState.BuildId };
        snapshot.WaitPoints.AddRange(entries);
        var message = new RealtimeDebugger.Protocol.Messages.ObservationConfigurationMessage();
        message.ProjectSnapshots.Add(snapshot);
        return message;
    }

    private static ProjectRuntimeState CreateProjectState()
        => ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object)));
}

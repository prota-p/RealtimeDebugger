using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Application.Inspect;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using RealtimeDebugger.Tests.Unit.Support;
using System.Diagnostics;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.WaitPoint;

/// <summary>
/// Latest Inspect while held. Verifies that even for a thread held at an infinite gate (= a situation where
/// the SynchronizationContext of the Capture Context cannot pump), internal dispatch to the endpoint dedicated to Wait
/// evaluates the Inspect on the held thread, and that the thread returns to the Wait after the evaluation. The public request format does not change.
/// </summary>
public sealed class WaitPointStoppedInspectTests
{
    // The window of the negative check (that the waiter is not released after the evaluation). If it is released by mistake Join returns at once, so this length catches it.
    private static readonly TimeSpan StillWaitingProbe = TimeSpan.FromMilliseconds(150);

    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();

    [Fact]
    public async Task InspectDuringInfiniteWait_ShouldEvaluateOnWaitingThread_AndReturnToWait()
    {
        var fixture = CreateFixture(out var registry, out var controller, out var service, out var sender);
        var probe = new ThreadRecordingValue();
        var waiter = StartCapturingWaiter(fixture, controller, registry, probe, out var waiterThreadId);

        try
        {
            // Sends an Inspect in a situation where normal dispatch would be CancelledBeforeStart (the context cannot pump)
            var request = CreateRequest(fixture.ProjectState);
            await service.HandleAsync(request);
            var response = await sender.WaitForInspectResponseAsync(request.RequestId);

            // Evaluated on the held thread (the depth 1 expansion reads the Probe getter)
            Assert.Equal(InspectResponseStatus.Success, response.Status);
            Assert.Equal(waiterThreadId, probe.RecordedThreadId);

            // After the evaluation, the thread is back in the Wait (it has not been released)
            Assert.False(waiter.Join(StillWaitingProbe), "Waiter must return to waiting after the inspect evaluation.");

            // Serialization: the second one is also evaluated on the same held thread
            probe.RecordedThreadId = 0;
            var second = CreateRequest(fixture.ProjectState);
            await service.HandleAsync(second);
            Assert.Equal(InspectResponseStatus.Success, (await sender.WaitForInspectResponseAsync(second.RequestId)).Status);
            Assert.Equal(waiterThreadId, probe.RecordedThreadId);
        }
        finally
        {
            controller.ApplySnapshot(fixture.ProjectState, []);
        }

        Assert.True(waiter.Join(UnitTimeouts.Hang), "Waiter must be released by removing the entry.");

        Assert.False(registry.TryGet(waiterThreadId, out _));
    }

    [Fact]
    public async Task InspectDuringInfiniteWait_ShouldTimeOut_WithoutWaitPointAwareDispatch()
    {
        // A control experiment for the problem that the endpoint dedicated to Wait solves: without the endpoint (SynchronizationContext dispatch only),
        // the context of the held thread cannot pump, and the result is EvaluationTimedOut.
        var fixture = CreateFixture(
            out var registry,
            out var controller,
            out var service,
            out var sender,
            waitPointAwareDispatch: false,
            options: new InspectEvaluationOptions { EvaluationStartTimeoutMs = 100 });
        var probe = new ThreadRecordingValue();
        var waiter = StartCapturingWaiter(fixture, controller, registry, probe, out _);

        try
        {
            var request = CreateRequest(fixture.ProjectState);
            await service.HandleAsync(request);
            var response = await sender.WaitForInspectResponseAsync(request.RequestId);

            Assert.Equal(InspectResponseStatus.EvaluationTimedOut, response.Status);
            Assert.Equal(0, probe.RecordedThreadId);
        }
        finally
        {
            controller.ApplySnapshot(fixture.ProjectState, []);
        }

        Assert.True(waiter.Join(UnitTimeouts.Hang));
    }

    [Fact]
    public async Task Dispatcher_ShouldFallbackToSynchronizationContext_WhenThreadIsNotWaiting()
    {
        // The same shape as the race where the Wait is released after the entry is fixed and before dispatch: without an endpoint in the registry, it is evaluated by the normal path
        var registry = new WaitPointInspectEndpointRegistry();
        var dispatcher = new WaitPointAwareCaptureContextDispatcher(
            registry, new SynchronizationContextCaptureContextDispatcher(TimeProvider.System), TimeProvider.System);
        var executedOn = 0;
        var context = new InlineSynchronizationContext();

        var result = await dispatcher.DispatchAsync(
            new CaptureContextToken(context, capturingThreadId: 12345),
            () => executedOn = Environment.CurrentManagedThreadId,
            TimeSpan.FromSeconds(5));

        Assert.Equal(RealtimeDebugger.Instrumentation.Application.CaptureContext.CaptureContextDispatchResult.Completed, result);
        Assert.NotEqual(0, executedOn);
    }

    [Fact]
    public void Endpoint_ShouldRejectPostAfterClose_AndDrainAcceptedWork()
    {
        var endpoint = new WaitPointInspectEndpoint();
        var executed = false;
        Assert.True(endpoint.TryPost(() => executed = true));

        endpoint.Close();
        Assert.False(endpoint.TryPost(() => { }));

        // Work accepted before Close is run to the end by the final drain on the released thread
        endpoint.DrainAndExecute();
        Assert.True(executed);
    }

    /// <summary>A thread fitted with a SynchronizationContext that is not pumped captures → is held at an infinite gate (reproduces a UI / Unity main thread held at a gate).</summary>
    private static Thread StartCapturingWaiter(
        Fixture fixture,
        WaitPointGateController controller,
        WaitPointInspectEndpointRegistry registry,
        ThreadRecordingValue probe,
        out int waiterThreadId)
    {
        var threadIdBox = new int[1];
        var captured = new ManualResetEventSlim(initialState: false);
        var waiter = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingSynchronizationContext());
            threadIdBox[0] = Environment.CurrentManagedThreadId;
            fixture.ProjectState.CaptureTraceValues(
                3,
                [probe],
                new SynchronizationContextCaptureContextAccessor().CaptureCurrent());
            captured.Set();
            controller.Wait(fixture.ProjectState, 3);
        })
        {
            IsBackground = true,
        };
        waiter.Start();

        Assert.True(captured.Wait(UnitTimeouts.Hang), "Capture did not complete on the waiter thread.");
        waiterThreadId = threadIdBox[0];

        // Waits until the endpoint is registered (= it is established as held). Without waiting here, it goes to normal dispatch and becomes flaky
        var timeout = Stopwatch.StartNew();
        while (!registry.TryGet(waiterThreadId, out _))
        {
            Assert.True(timeout.Elapsed < UnitTimeouts.Hang, "Waiter thread did not park on the infinite gate.");
            Thread.Yield();
        }

        return waiter;
    }

    private Fixture CreateFixture(
        out WaitPointInspectEndpointRegistry registry,
        out WaitPointGateController controller,
        out InspectEvaluationService service,
        out RecordingObservationMessageSender sender,
        bool waitPointAwareDispatch = true,
        InspectEvaluationOptions? options = null)
    {
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        projectState.ApplyTracepointSnapshot([0b1000]);

        registry = new WaitPointInspectEndpointRegistry();
        controller = new WaitPointGateController(new TraceEventBuffer(), new StoppedThreadRegistry(), registry);
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);

        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        sender = new RecordingObservationMessageSender();
        var synchronizationContextDispatcher = new SynchronizationContextCaptureContextDispatcher(TimeProvider.System);
        service = DebuggeeRuntimeGraphFactory.CreateInspectEvaluationService(
            repository,
            inspectionService,
            ExpressionCompiler,
            sender,
            options,
            waitPointAwareDispatch
                ? new WaitPointAwareCaptureContextDispatcher(registry, synchronizationContextDispatcher, TimeProvider.System)
                : synchronizationContextDispatcher);

        return new Fixture(projectState, inspectionService);
    }

    private sealed record Fixture(ProjectRuntimeState ProjectState, TraceValueInspectionService InspectionService);

    private static InspectRequestMessage CreateRequest(ProjectRuntimeState projectState)
        => new()
        {
            RequestId = Guid.NewGuid().ToString("N"),
            BuildIdGuid = projectState.BuildId,
            StatementId = 3,
            Expression = "value"
        };

    /// <summary>A context that does not run Post (reproduces a UI thread that is held at a gate and cannot pump).</summary>
    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // A held thread cannot pump its message queue = do nothing
        }
    }

    /// <summary>A context that runs Post immediately on the calling thread (for verifying the fallback path).</summary>
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    /// <summary>A probe that records the thread the getter runs on. Uses the fact that the depth 1 expansion reads the Probe getter.</summary>
    private sealed class ThreadRecordingValue
    {
        public volatile int RecordedThreadId;

        public int Probe
        {
            get
            {
                RecordedThreadId = Environment.CurrentManagedThreadId;
                return 42;
            }
        }
    }
}

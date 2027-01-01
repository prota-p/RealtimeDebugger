using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Application.Inspect;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using RealtimeDebugger.Tests.Unit.Support;
using System.Diagnostics;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Inspect;

/// <summary>
/// Bounded asynchronous evaluation of Inspect:
/// verifies fixing at acceptance, immediate admission, Capture Context dispatch, and the start timeout.
/// Responses are observed with a recording sender as "messages actually sent" (does not depend on internal state).
/// </summary>
public sealed class InspectEvaluationServiceTests
{
    /// <summary>The interval between admission retries (the pace of retries, not a wait). The slot is returned in the finally after the response is sent, so a short gap is left before the next try.</summary>
    private static readonly TimeSpan AdmissionRetryInterval = TimeSpan.FromMilliseconds(10);

    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();

    private readonly TraceValueInspectionService _inspectionService = new(new ClrTypeNameResolver());

    // The start timeout is counted on a fake clock. In real time, tests that expect success would rely on "the pump runs before the timeout".
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public async Task Evaluation_ShouldRunOnCaptureContextThread()
    {
        var (projectState, service, sender) = CreateFixture();
        var context = new ManualSynchronizationContext();
        var probe = new ThreadRecordingValue();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, [probe],new CaptureContextToken(context, 0));

        var request = CreateRequest(projectState);
        await service.HandleAsync(request);
        await context.WaitForPendingAsync();
        var pumpThreadId = context.PumpAllOnDedicatedThread();
        var response = await sender.WaitForInspectResponseAsync(request.RequestId);

        // The getter is evaluated on the thread of the thread-affine test double (the manually pumped context)
        Assert.Equal(InspectResponseStatus.Success, response.Status);
        Assert.Equal(pumpThreadId, probe.RecordedThreadId);
        Assert.NotEqual(0, probe.RecordedThreadId);
    }

    [Fact]
    [Trait("Spec", "Spec.Inspect.TimeoutDoesNotAbort")]
    public async Task Evaluation_ShouldReturnEvaluationTimedOut_WhenContextDoesNotStart_AndNotRunGetterLater()
    {
        var (projectState, service, sender) = CreateFixture(new InspectEvaluationOptions { EvaluationStartTimeoutMs = 50 });
        var context = new ManualSynchronizationContext();
        var probe = new ThreadRecordingValue();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, [probe],new CaptureContextToken(context, 0));

        var request = CreateRequest(projectState);
        await service.HandleAsync(request);
        await _time.WaitForTimerAsync(1, TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMilliseconds(50));
        var response = await sender.WaitForInspectResponseAsync(request.RequestId);

        Assert.Equal(InspectResponseStatus.EvaluationTimedOut, response.Status);

        // Even if the context resumes after the timeout, the cancelled callback does not run the getter late
        context.PumpAll();
        Assert.Equal(0, probe.RecordedThreadId);
    }

    [Fact]
    [Trait("Spec", "Spec.Inspect.FixedAtAccept")]
    public async Task Evaluation_ShouldUseSnapshotFixedAtAdmission_NotLaterTraceHit()
    {
        var (projectState, service, sender) = CreateFixture();
        var context = new ManualSynchronizationContext();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["fixed-at-admission"],new CaptureContextToken(context, 0));

        var request = CreateRequest(projectState);
        await service.HandleAsync(request);

        // A later TraceHit after acceptance and removing the Tracepoint do not affect the fixed query target
        projectState.CaptureTraceValues(3, ["later-capture"],CaptureContextToken.None);
        projectState.ApplyTracepointSnapshot([0]);

        await context.WaitForPendingAsync();
        context.PumpAllOnDedicatedThread();
        var response = await sender.WaitForInspectResponseAsync(request.RequestId);

        Assert.Equal(InspectResponseStatus.Success, response.Status);
        Assert.Equal("fixed-at-admission", response.Result.Summary);
    }

    [Fact]
    public async Task Admission_ShouldReturnEvaluationBusyImmediately_ForFifthConcurrentRequest()
    {
        var (projectState, service, sender) = CreateFixture();
        var context = new ManualSynchronizationContext();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],new CaptureContextToken(context, 0));

        var admittedRequests = new List<InspectRequestMessage>();
        for (var i = 0; i < 4; i++)
        {
            var request = CreateRequest(projectState);
            await service.HandleAsync(request);
            admittedRequests.Add(request);
        }

        // Wait until all 4 evaluations are dispatched to the context (= they hold execution slots)
        await context.WaitForPendingAsync(expectedCount: 4);

        // The fifth is not put in a wait queue, and is EvaluationBusy immediately
        var fifth = CreateRequest(projectState);
        await service.HandleAsync(fifth);
        Assert.Equal(InspectResponseStatus.EvaluationBusy, (await sender.WaitForInspectResponseAsync(fifth.RequestId)).Status);

        context.PumpAllOnDedicatedThread();
        foreach (var request in admittedRequests)
        {
            Assert.Equal(InspectResponseStatus.Success, (await sender.WaitForInspectResponseAsync(request.RequestId)).Status);
        }

        // Confirm that the execution slots are returned (they are returned after the response is sent, so this is observed by retrying admission)
        var recovered = await WaitUntilAdmittedAsync(service, sender, projectState, context);
        Assert.Equal(InspectResponseStatus.Success, recovered.Status);
    }

    [Fact]
    public async Task Evaluation_ShouldReturnError_AndReleaseSlot_WhenDispatchRequestFailsSynchronously()
    {
        var (projectState, service, sender) = CreateFixture(new InspectEvaluationOptions { MaxConcurrentEvaluations = 1 });
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],new CaptureContextToken(new ThrowingSynchronizationContext(), 0));

        var request = CreateRequest(projectState);
        await service.HandleAsync(request);
        var response = await sender.WaitForInspectResponseAsync(request.RequestId);

        // A synchronous failure of the dispatch request itself is not rounded to EvaluationTimedOut; the response is an Error with the reason
        Assert.Equal(InspectResponseStatus.Error, response.Status);
        Assert.Contains("dispatch", response.ErrorSummary, StringComparison.OrdinalIgnoreCase);

        // The execution slot (limit 1) has been released, so the next request is admitted without becoming Busy (dispatch fails again and it is an Error)
        var next = await WaitUntilAdmittedAsync(service, sender, projectState, context: null);
        Assert.Equal(InspectResponseStatus.Error, next.Status);
    }

    [Fact]
    public async Task CompilationRejection_ShouldRespondWithoutDispatchingToCaptureContext()
    {
        var (projectState, service, sender) = CreateFixture();
        var context = new ManualSynchronizationContext();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],new CaptureContextToken(context, 0));

        var request = CreateRequest(projectState, expression: "value..[");
        await service.HandleAsync(request);
        var response = await sender.WaitForInspectResponseAsync(request.RequestId);

        // Compiling the expression (and the rejection response) completes on the worker, and nothing is requested of the Capture Context
        Assert.Equal(InspectResponseStatus.Success, response.Status);
        Assert.NotNull(response.CompilationResult);
        Assert.Null(response.Result);
        Assert.Equal(0, context.PendingCount);
    }

    [Fact]
    public void HandleAsync_ShouldReturnSynchronously_WhileEvaluationIsPending()
    {
        var (projectState, service, _) = CreateFixture();
        var context = new ManualSynchronizationContext();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],new CaptureContextToken(context, 0));

        // The evaluation (and waiting for the timeout) does not block the receive loop, so later configuration messages can be handled
        var handleTask = service.HandleAsync(CreateRequest(projectState));
        Assert.True(handleTask.IsCompleted);

        projectState.ApplyTracepointSnapshot([0b1000]);
        context.PumpAll();
    }

    private (ProjectRuntimeState ProjectState, InspectEvaluationService Service, RecordingObservationMessageSender Sender) CreateFixture(
        InspectEvaluationOptions? options = null)
    {
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var sender = new RecordingObservationMessageSender();
        var service = DebuggeeRuntimeGraphFactory.CreateInspectEvaluationService(
            repository, _inspectionService, ExpressionCompiler, sender, options, new SynchronizationContextCaptureContextDispatcher(_time));
        return (projectState, service, sender);
    }

    private static InspectRequestMessage CreateRequest(ProjectRuntimeState projectState, string expression = "value")
        => new()
        {
            RequestId = Guid.NewGuid().ToString("N"),
            BuildIdGuid = projectState.BuildId,
            StatementId = 3,
            Expression = expression
        };

    /// <summary>
    /// Retries admission until the execution slot is returned, and returns the response other than Busy.
    /// The slot is returned in the finally after the response is sent, so this absorbs the gap between observing the response and completing the return.
    /// </summary>
    private static async Task<InspectResponseMessage> WaitUntilAdmittedAsync(
        InspectEvaluationService service,
        RecordingObservationMessageSender sender,
        ProjectRuntimeState projectState,
        ManualSynchronizationContext? context)
    {
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            Assert.True(timeout.Elapsed < UnitTimeouts.Hang, "実行枠が返却されないまま timeout した");

            var request = CreateRequest(projectState);
            await service.HandleAsync(request);

            // The Busy response is sent synchronously on the receive loop, so whether it was admitted can be determined at this point
            if (sender.TryGetInspectResponse(request.RequestId, out var immediate)
                && immediate.Status == InspectResponseStatus.EvaluationBusy)
            {
                await Task.Delay(AdmissionRetryInterval, TestContext.Current.CancellationToken);
                continue;
            }

            if (context != null)
            {
                await context.WaitForPendingAsync();
                context.PumpAllOnDedicatedThread();
            }

            return await sender.WaitForInspectResponseAsync(request.RequestId);
        }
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

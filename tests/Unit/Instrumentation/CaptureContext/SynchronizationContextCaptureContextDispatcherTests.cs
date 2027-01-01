using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.CaptureContext;

/// <summary>
/// The state machine of Capture Context dispatch:
/// the start timeout takes effect only before the evaluation starts, a callback that has started is not interrupted, and a cancelled callback is not run late.
/// </summary>
/// <remarks>
/// The start timeout advances on a fake clock. In real time, "the evaluation starts before the timeout" would rely on how fast the pump thread starts,
/// and in a full test run under high load the start exceeds the timeout and the premise breaks.
/// </remarks>
public sealed class SynchronizationContextCaptureContextDispatcherTests
{
    // An input value passed to the product (the start timeout), not a limit on how long the test waits.
#pragma warning disable RTD1602
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMilliseconds(50);
#pragma warning restore RTD1602

    /// <summary>
    /// The window for the negative check (a callback that has started does not complete by a false timeout). The timeout has already fired by <c>Advance</c>,
    /// and this window only waits for the continuations after the firing to run out, so an implementation that completes it by mistake completes within it.
    /// </summary>
    private static readonly TimeSpan NotCompletedWindow = TimeSpan.FromMilliseconds(200);

    private readonly ManualTimeProvider _time = new();
    private readonly SynchronizationContextCaptureContextDispatcher _dispatcher;

    public SynchronizationContextCaptureContextDispatcherTests() => _dispatcher = new(_time);

    [Fact]
    public async Task Dispatch_ShouldRunEvaluationOnContextThread_AndComplete()
    {
        var context = new ManualSynchronizationContext();
        var evaluationThreadId = 0;
        var dispatchTask = _dispatcher.DispatchAsync(
            new CaptureContextToken(context, 0),
            () => evaluationThreadId = Environment.CurrentManagedThreadId,
            TimeSpan.FromSeconds(5));

        var pumpThreadId = context.PumpAllOnDedicatedThread();

        Assert.Equal(CaptureContextDispatchResult.Completed, await dispatchTask);
        Assert.Equal(pumpThreadId, evaluationThreadId);
        Assert.NotEqual(0, evaluationThreadId);
    }

    [Fact]
    public async Task Dispatch_ShouldNotContinueOnContextThread_AfterCompletion()
    {
        var context = new ManualSynchronizationContext();
        var dispatchTask = _dispatcher.DispatchAsync(
            new CaptureContextToken(context, 0), () => { }, TimeSpan.FromSeconds(5));

        var pumpThreadId = context.PumpAllOnDedicatedThread();
        await dispatchTask;

        // Because of RunContinuationsAsynchronously, the continuation after await (equivalent to sending the response)
        // does not run on the thread of the Capture Context
        Assert.NotEqual(pumpThreadId, Environment.CurrentManagedThreadId);
    }

    [Fact]
    public async Task Dispatch_ShouldReturnCancelledBeforeStart_WhenContextDoesNotStartWithinTimeout()
    {
        var context = new ManualSynchronizationContext();
        var evaluationRan = false;

        var dispatchTask = _dispatcher.DispatchAsync(
            new CaptureContextToken(context, 0),
            () => evaluationRan = true,
            StartTimeout);
        await _time.WaitForTimerAsync(1, TestContext.Current.CancellationToken);
        _time.Advance(StartTimeout);

        Assert.Equal(CaptureContextDispatchResult.CancelledBeforeStart, await dispatchTask);
        Assert.False(evaluationRan);

        // Even if the context starts running after the timeout, the cancelled callback does not run user code
        var executedCallbacks = context.PumpAll();
        Assert.Equal(1, executedCallbacks);
        Assert.False(evaluationRan);
    }

    [Fact]
    [Trait("Spec", "Spec.Inspect.TimeoutDoesNotAbort")]
    public async Task Dispatch_ShouldWaitForCompletion_WhenCallbackStartsBeforeTimeout()
    {
        var context = new ManualSynchronizationContext();
        using var evaluationGate = new ManualResetEventSlim(initialState: false);
        using var evaluationStarted = new ManualResetEventSlim(initialState: false);
        var dispatchTask = _dispatcher.DispatchAsync(
            new CaptureContextToken(context, 0),
            () =>
            {
                evaluationStarted.Set();
                // Keeps running past the start timeout (a callback that has started does not become a false timeout)
                evaluationGate.Wait(UnitTimeouts.Hang);
            },
            StartTimeout);

        var pumpThread = new Thread(() => context.PumpAll()) { IsBackground = true };
        pumpThread.Start();
        Assert.True(evaluationStarted.Wait(UnitTimeouts.Hang, TestContext.Current.CancellationToken));

        // Let the start timeout elapse while the callback stays Running
        await _time.WaitForTimerAsync(1, TestContext.Current.CancellationToken);
        _time.Advance(StartTimeout);

        // The negative check (a callback that has started does not complete by a false timeout)
        await Task.Delay(NotCompletedWindow, TestContext.Current.CancellationToken);
        Assert.False(dispatchTask.IsCompleted);

        evaluationGate.Set();
        pumpThread.Join();

        Assert.Equal(CaptureContextDispatchResult.Completed, await dispatchTask);
    }

    [Fact]
    public async Task Dispatch_ShouldPropagateSynchronousPostFailure()
    {
        var context = new ThrowingSynchronizationContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _dispatcher.DispatchAsync(
            new CaptureContextToken(context, 0), () => { }, TimeSpan.FromSeconds(1)));
    }
}

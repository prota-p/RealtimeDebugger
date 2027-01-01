using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary>State machine of the callback execution for one Capture Context dispatch. Common regardless of the dispatch target (SynchronizationContext / endpoint dedicated to waits).</summary>
/// <remarks>
/// The start timeout takes effect only while Pending, and a cancelled callback never executes user code
/// even if the execution context starts running after the timeout. If the callback transitions to Running first, the timeout does not take effect and completion is awaited
/// (code that has started is never interrupted).
/// </remarks>
internal sealed class CaptureContextCallbackExecution
{
    private const int Pending = 0;
    private const int Running = 1;
    private const int CancelledBeforeStart = 2;

    private readonly Action _evaluation;
    private readonly TimeProvider _timeProvider;
    private int _state = Pending;

    // RunContinuationsAsynchronously: never let the continuation of the completion notification (sending the response) continue on the thread of the execution context
    private readonly TaskCompletionSource<bool> _completion =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public CaptureContextCallbackExecution(Action evaluation, TimeProvider timeProvider)
    {
        _evaluation = evaluation ?? throw new ArgumentNullException(nameof(evaluation));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public void RunIfNotCancelled()
    {
        if (Interlocked.CompareExchange(ref _state, Running, Pending) != Pending)
        {
            // Already CancelledBeforeStart by the timeout. Never execute user code on an execution context that started running late
            return;
        }

        try
        {
            _evaluation();
            _completion.TrySetResult(true);
        }
#pragma warning disable RTD1801 // An evaluation exception is passed to the waiter (TrySetException; the waiter puts it in the Inspect response)
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _completion.TrySetException(ex);
        }
    }

    /// <summary>Waits for completion with a start timeout. CancelledBeforeStart if it does not start by the timeout; if it has started, waits until completion and returns Completed.</summary>
    public async Task<CaptureContextDispatchResult> AwaitStartOrCompletionAsync(TimeSpan startTimeout)
    {
        using (var timeoutCancellation = new CancellationTokenSource())
        {
            var completedFirst = await Task.WhenAny(
                _completion.Task,
                _timeProvider.Delay(startTimeout, timeoutCancellation.Token)).ConfigureAwait(false);

            if (completedFirst == _completion.Task)
            {
                timeoutCancellation.Cancel();
                await _completion.Task.ConfigureAwait(false);
                return CaptureContextDispatchResult.Completed;
            }
        }

        if (Interlocked.CompareExchange(ref _state, CancelledBeforeStart, Pending) == Pending)
        {
            return CaptureContextDispatchResult.CancelledBeforeStart;
        }

        // The callback had transitioned to Running before the timeout. Wait for completion instead of reporting a false timeout
        await _completion.Task.ConfigureAwait(false);
        return CaptureContextDispatchResult.Completed;
    }
}

using System.Collections.Concurrent;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>
/// A SynchronizationContext that accumulates posted callbacks and lets the test run (pump) them at any time and on any thread.
/// Deterministically imitates a thread-affine Capture Context such as the main thread of Unity / WPF.
/// </summary>
internal sealed class ManualSynchronizationContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

    // Protects: the callback count signals being waited for (Post comes from the evaluation thread, and the waiting from the test thread).
    private readonly Lock _waiterGate = new();
    private readonly List<(int RequiredCount, TaskCompletionSource Completion)> _pendingWaiters = [];

    public int PendingCount => _queue.Count;

    public override void Post(SendOrPostCallback d, object? state)
    {
        _queue.Enqueue((d, state));
        SignalPendingWaiters();
    }

    /// <summary>Waits until <paramref name="expectedCount"/> callbacks have accumulated. The dispatch itself is the signal, so there is no real-time polling.</summary>
    public Task WaitForPendingAsync(int expectedCount = 1)
    {
        TaskCompletionSource source;
        lock (_waiterGate)
        {
            if (_queue.Count >= expectedCount)
            {
                return Task.CompletedTask;
            }

            source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingWaiters.Add((expectedCount, source));
        }

        return source.Task.WaitAsync(UnitTimeouts.Hang,TestContext.Current.CancellationToken);
    }

    private void SignalPendingWaiters()
    {
        lock (_waiterGate)
        {
            for (var i = _pendingWaiters.Count - 1; i >= 0; i--)
            {
                if (_queue.Count >= _pendingWaiters[i].RequiredCount)
                {
                    _pendingWaiters[i].Completion.TrySetResult();
                    _pendingWaiters.RemoveAt(i);
                }
            }
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
        => throw new NotSupportedException("Send is not used by the dispatcher under test.");

    /// <summary>Runs all accumulated callbacks on the calling thread. Returns the number run.</summary>
    public int PumpAll()
    {
        var executed = 0;
        while (_queue.TryDequeue(out var entry))
        {
            entry.Callback(entry.State);
            executed++;
        }

        return executed;
    }

    /// <summary>Starts one dedicated thread, runs all callbacks on it, and waits for completion. Returns the ManagedThreadId of the thread that ran them.</summary>
    public int PumpAllOnDedicatedThread()
    {
        var threadId = 0;
        var thread = new Thread(() =>
        {
            threadId = Environment.CurrentManagedThreadId;
            PumpAll();
        })
        {
            IsBackground = true
        };
        thread.Start();
        thread.Join();
        return threadId;
    }
}

/// <summary>A SynchronizationContext whose Post always throws a synchronous exception (imitates a disposed context).</summary>
internal sealed class ThrowingSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state)
        => throw new InvalidOperationException("The synchronization context has been torn down.");
}

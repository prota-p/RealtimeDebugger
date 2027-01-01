using RealtimeDebugger.UI.Eventing;

namespace RealtimeDebugger.Tests.Fixtures.UI;

/// <summary>Runs the work in place, so that a pane's test reads the result right after the operation (no thread, no wait).</summary>
internal sealed class InlineBackgroundRunner : IBackgroundRunner
{
    public Task<T> RunAsync<T>(Func<T> work) => Task.FromResult(work());
}

/// <summary>Holds each piece of work until the test releases it: the state "the work is running" stays for as long as the test needs.</summary>
internal sealed class HeldBackgroundRunner : IBackgroundRunner
{
    // The pane hands work over on the renderer's thread, and the test releases it on its own.
    private readonly Lock _gate = new();
    private readonly Queue<Action> _held = new();
    private int _startedCount;

    /// <summary>The number of pieces of work handed over so far (released or not).</summary>
    public int StartedCount
    {
        get
        {
            lock (_gate)
            {
                return _startedCount;
            }
        }
    }

    public Task<T> RunAsync<T>(Func<T> work)
    {
        // The continuation runs inside Release (not posted elsewhere), so the test sees the result when Release returns.
        var completion = new TaskCompletionSource<T>();
        lock (_gate)
        {
            _startedCount++;
            _held.Enqueue(() =>
            {
                try
                {
                    completion.SetResult(work());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
        }

        return completion.Task;
    }

    /// <summary>Runs the oldest held work to its end, on the calling thread.</summary>
    public void Release()
    {
        Action work;
        lock (_gate)
        {
            work = _held.Dequeue();
        }

        work();
    }
}

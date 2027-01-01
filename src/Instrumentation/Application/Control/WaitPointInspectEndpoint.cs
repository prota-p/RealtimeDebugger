using System;
using System.Collections.Concurrent;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.Control;

/// <summary>Wait-only execution endpoint through which a thread held at a WaitPoint gate (finite or indefinite) accepts only Inspect evaluations.</summary>
/// <remarks>
/// The thread does not pump the normal message queue; inside the wait loop it runs only the work that arrives here and returns to the Wait.
/// The race with release is closed by "<see cref="TryPost"/> after Close is rejected and goes to normal dispatch" and "work accepted before Close is drained last by the released thread".
/// Work that enters the tiny window between them is not run, and the caller's limit (EvaluationTimedOut) returns the response.
/// </remarks>
internal sealed class WaitPointInspectEndpoint
{
    private readonly ConcurrentQueue<Action> _work = new ConcurrentQueue<Action>();
    // Not disposed: to avoid creating a race between Set in TryPost and Dispose (a short-lived object per waiter).
    private readonly AutoResetEvent _workSignal = new AutoResetEvent(initialState: false);
    private volatile bool _closed;

    /// <summary>Signal of work arrival that the wait loop includes in WaitAny.</summary>
    public WaitHandle WorkSignal => _workSignal;

    /// <summary>Posts work. Returns false if the endpoint is already closed (the thread has been released), and the caller falls back to normal dispatch.</summary>
    public bool TryPost(Action work)
    {
        if (work == null)
        {
            throw new ArgumentNullException(nameof(work));
        }

        if (_closed)
        {
            return false;
        }

        _work.Enqueue(work);
        _workSignal.Set();
        return true;
    }

    /// <summary>Rejects every later TryPost. Called by the released thread before the final drain.</summary>
    public void Close() => _closed = true;

    /// <summary>Runs all the accumulated work to the end on the calling thread (= the waiting thread). Exceptions from the work are never leaked to the wait loop.</summary>
    public void DrainAndExecute()
    {
        while (_work.TryDequeue(out var work))
        {
            try
            {
                work();
            }
#pragma warning disable RTD1801 // For a request that cannot be answered, the requesting debugger answers at its wait limit
            catch
#pragma warning restore RTD1801
            {
                // The state machine on the dispatch side (CallbackExecution) has already converted evaluation exceptions into a response. This only protects the wait loop.
            }
        }
    }
}

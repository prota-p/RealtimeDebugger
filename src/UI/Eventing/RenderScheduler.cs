using System.Threading;
using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.UI.Eventing;

/// <summary>
/// Merges change notifications arriving from multiple threads into at most one redraw per renderer pass.
/// </summary>
/// <remarks>
/// <para>
/// If every notification posted <c>InvokeAsync(StateHasChanged)</c>, N runs would queue N items in the render queue every tick.
/// This only does "do not post if an unprocessed request already exists"; drawing always reads the latest from the store (the request carries no contents).
/// </para>
/// <para>
/// A render failure is passed to <paramref name="reportFailure"/>, and the error boundary around the pane replaces the pane with a notice bar and logs it (so that it does not silently stop with an old display).
/// </para>
/// </remarks>
internal sealed class RenderScheduler(Func<Action, Task> invokeAsync, Action render, ILogger log, Func<Exception, Task>? reportFailure = null)
{
    // A single flag touched only by the observation thread and the renderer, so toggle 0/1 with Interlocked instead of bringing in a lock.
    private int _scheduled;
    private volatile bool _stopped;

    /// <summary>Requests a redraw. May be called from any thread.</summary>
    public void Request()
    {
        if (_stopped || Interlocked.Exchange(ref _scheduled, 1) != 0)
        {
            return;
        }

        // The returned Task is not awaited. A render failure is caught inside Run and passed to the error boundary, so no exception that should be observed remains here.
        _ = invokeAsync(Run);
    }

    /// <summary>Stops later requests and the drawing of unprocessed requests (called from the pane's Dispose).</summary>
    public void Stop() => _stopped = true;

    private void Run()
    {
        // Resume accepting first. A notification that arrives during drawing leads to the next pass (in the reverse order, notifications during drawing would be lost).
        Volatile.Write(ref _scheduled, 0);

        if (_stopped)
        {
            return;
        }

        try
        {
            render();
        }
        catch (Exception ex)
        {
            if (reportFailure is null)
            {
                // Invisible panes, which have nowhere to pass it, wrap the evaluation itself in FocusPolicyGuard. Only log here.
                log.LogWarning(ex, "Pane render failed");
                return;
            }

            // The error boundary logs it (writing it here would log it twice).
            _ = reportFailure(ex);
        }
    }
}

namespace RealtimeDebugger.UI.Eventing;

/// <summary>
/// Runs one piece of a pane's work at a time off the renderer, and applies its result back on the renderer.
/// </summary>
/// <remarks>
/// <para>
/// For work that reads everything retained: on the renderer, every pane of the Viewpoint would wait for it. A request that cannot start is only remembered;
/// when it can start, <paramref name="retry"/> is called and the pane asks again with the state of that time (the states in between are skipped).
/// </para>
/// <para>
/// Pacing: the next one starts only after <see cref="PaceFactor"/> times the duration of the previous one has passed since it ended (a bound on the CPU the work takes).
/// </para>
/// <para>Every member is called on the renderer and the state is touched only there, so there is no lock.</para>
/// </remarks>
/// <param name="retry">Called on the renderer when a remembered request can start. The pane calls <see cref="TryStart"/> again from it.</param>
/// <param name="reportFailure">Receives a failure of the work or of applying its result (the error boundary around the pane).</param>
internal sealed class PacedBackgroundWork(
    IBackgroundRunner runner, Func<Action, Task> invokeAsync, Action retry, TimeProvider time, Func<Exception, Task> reportFailure)
{
    internal const int PaceFactor = 2;

    private bool _isRunning;
    private bool _isWaiting;
    private bool _isUrgentWaiting;
    private bool _isTimerArmed;
    private bool _isStopped;
    private long _lastEnd;
    private TimeSpan _lastDuration;
    private ITimer? _timer;

    public bool IsRunning => _isRunning;

    /// <summary>A request is remembered and has not started yet (what is shown is older than what was asked for).</summary>
    public bool IsWaiting => _isWaiting;

    /// <summary>
    /// Starts <paramref name="work"/> off the renderer if it can start now, and later calls <paramref name="apply"/> with its result on the renderer.
    /// If it cannot start now, returns false and remembers the request (<c>retry</c> is called when it can).
    /// </summary>
    /// <param name="isUrgent">A person is waiting for the result: do not wait for the pacing.</param>
    public bool TryStart<T>(Func<T> work, Action<T> apply, bool isUrgent = false)
    {
        if (_isStopped)
        {
            return false;
        }

        // An urgent request that had to wait stays urgent when it is asked again from retry.
        isUrgent |= _isUrgentWaiting;
        if (_isRunning)
        {
            _isWaiting = true;
            _isUrgentWaiting = isUrgent;
            return false;
        }

        if (!isUrgent && (PaceFactor * _lastDuration) - time.GetElapsedTime(_lastEnd) is var wait && wait > TimeSpan.Zero)
        {
            _isWaiting = true;
            ArmTimer(wait);
            return false;
        }

        _isWaiting = false;
        _isUrgentWaiting = false;
        _isRunning = true;
        _ = RunAsync(work, apply);
        return true;
    }

    /// <summary>Stops applying results and starting runs (a run already started ends by itself, and its result is dropped).</summary>
    public void Stop()
    {
        _isStopped = true;
        _timer?.Dispose();
        _timer = null;
    }

    private async Task RunAsync<T>(Func<T> work, Action<T> apply)
    {
        var start = time.GetTimestamp();
        T? result = default;
        Exception? failure = null;
        try
        {
            result = await runner.RunAsync(work).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        var duration = time.GetElapsedTime(start);
        await invokeAsync(() => Complete(result!, apply, failure, duration)).ConfigureAwait(false);
    }

    private void Complete<T>(T result, Action<T> apply, Exception? failure, TimeSpan duration)
    {
        _isRunning = false;
        _lastDuration = duration;
        _lastEnd = time.GetTimestamp();
        if (_isStopped)
        {
            return;
        }

        if (failure is null)
        {
            try
            {
                apply(result);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }

        if (failure is not null)
        {
            _ = reportFailure(failure);
        }

        if (_isWaiting)
        {
            retry();
        }
    }

    private void ArmTimer(TimeSpan wait)
    {
        if (_isTimerArmed)
        {
            return;
        }

        _isTimerArmed = true;
        _timer?.Dispose();
        _timer = time.CreateTimer(_ => _ = invokeAsync(OnTimer), null, wait, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer()
    {
        _isTimerArmed = false;
        if (!_isStopped && _isWaiting && !_isRunning)
        {
            retry();
        }
    }
}

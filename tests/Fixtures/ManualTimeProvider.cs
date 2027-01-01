using System.Collections.Concurrent;

namespace RealtimeDebugger.Tests.Fixtures;

/// <summary>
/// A <see cref="TimeProvider"/> whose time the test advances, independent of real time (the README of tests/Unit「Reproduce async races deterministically」).
/// <see cref="Advance"/> deterministically advances the time (<see cref="GetUtcNow"/>), the timestamp (<c>GetElapsedTime</c>), and the timers (including <c>Task.Delay</c> through <c>TimeProvider</c>).
/// Timers can also be taken from <see cref="Timers"/> and fired by hand (to see a debounce settle, separately from the time).
/// </summary>
/// <remarks>Timers fire only once (period is not handled).</remarks>
/// <param name="localTimeZone">The time zone of <c>GetLocalNow()</c>. When omitted, the time zone of the machine (tests whose output contains local time fix it).</param>
internal sealed class ManualTimeProvider(DateTimeOffset initialUtcNow, TimeZoneInfo? localTimeZone = null) : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private readonly ConcurrentDictionary<int, TaskCompletionSource> _timerCreated = new();
    private long _ticks;

    public ManualTimeProvider()
        : this(DateTimeOffset.UnixEpoch)
    {
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override TimeZoneInfo LocalTimeZone => localTimeZone ?? base.LocalTimeZone;

    /// <summary>The timers created (in creation order).</summary>
    public IReadOnlyList<ManualTimer> Timers
    {
        get
        {
            lock (_gate)
            {
                return [.. _timers];
            }
        }
    }

    internal object Gate => _gate;

    internal long NowTicks => _ticks;

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return initialUtcNow + TimeSpan.FromTicks(_ticks);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ManualTimer timer;
        int index;
        lock (_gate)
        {
            timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            index = _timers.Count;
        }

        _timerCreated.GetOrAdd(index, _ => NewTcs()).TrySetResult();
        return timer;
    }

    /// <summary>Waits for the creation of the index-th timer (1-based). The synchronization point for the start of a Task.Delay through TimeProvider.</summary>
    public Task WaitForTimerAsync(int index, CancellationToken ct)
        => _timerCreated.GetOrAdd(index, _ => NewTcs()).Task.WaitAsync(ct);

    /// <summary>Advances the time and fires the timers that have expired.</summary>
    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due;
        lock (_gate)
        {
            _ticks += delta.Ticks;
            due = [.. _timers.Where(timer => timer.TryTakeDue(_ticks))];
        }

        // Run the callbacks outside the gate (allows the reentrancy of a callback creating a new timer).
        foreach (var timer in due)
        {
            timer.Invoke();
        }
    }

    private static TaskCompletionSource NewTcs()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>The timer created by <see cref="ManualTimeProvider"/>. Fires as time passes, and the test can also fire it explicitly.</summary>
internal sealed class ManualTimer : ITimer
{
    private const long NotScheduled = long.MaxValue;

    private readonly ManualTimeProvider _owner;
    private readonly TimerCallback _callback;
    private readonly object? _state;
    private long _dueAtTicks = NotScheduled;
    private bool _disposed;
    private int _changeCount;

    internal ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
    {
        _owner = owner;
        _callback = callback;
        _state = state;
    }

    /// <summary>The number of times it was scheduled with a finite due time (including the schedule at creation). Used to observe a debounce settle.</summary>
    public int ChangeCount
    {
        get
        {
            lock (_owner.Gate)
            {
                return _changeCount;
            }
        }
    }

    /// <summary>Whether it is scheduled (not disposed, and has a finite due time that has not fired).</summary>
    public bool IsScheduled
    {
        get
        {
            lock (_owner.Gate)
            {
                return !_disposed && _dueAtTicks != NotScheduled;
            }
        }
    }

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        lock (_owner.Gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                _dueAtTicks = NotScheduled;
            }
            else
            {
                _changeCount++;
                _dueAtTicks = _owner.NowTicks + dueTime.Ticks;
            }

            return true;
        }
    }

    /// <summary>Fires without waiting for the time, if scheduled.</summary>
    public void Fire()
    {
        lock (_owner.Gate)
        {
            if (_disposed || _dueAtTicks == NotScheduled)
            {
                return;
            }

            _dueAtTicks = NotScheduled;
        }

        Invoke();
    }

    /// <summary>Fires regardless of the state, imitating a callback that arrives late after disposal.</summary>
    public void FireEvenIfDisposed() => Invoke();

    /// <summary>If the due time has passed, removes the schedule and returns true. Call from inside the gate of <see cref="ManualTimeProvider"/>.</summary>
    internal bool TryTakeDue(long nowTicks)
    {
        if (_disposed || _dueAtTicks > nowTicks)
        {
            return false;
        }

        _dueAtTicks = NotScheduled;
        return true;
    }

    internal void Invoke() => _callback(_state);

    public void Dispose()
    {
        lock (_owner.Gate)
        {
            _disposed = true;
            _dueAtTicks = NotScheduled;
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

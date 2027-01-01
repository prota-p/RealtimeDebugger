using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.UI.Eventing;

namespace RealtimeDebugger.Tests.Unit.UI.Eventing;

/// <summary>The rules of a pane's work that runs off the renderer: one at a time, the states in between are skipped, paced by its own duration, and a person's operation does not wait.</summary>
public sealed class PacedBackgroundWorkTests
{
    private readonly HeldBackgroundRunner _runner = new();
    private readonly ManualTimeProvider _time = new();
    private readonly List<Exception> _failures = [];
    private readonly List<string> _applied = [];
    private int _retries;

    private PacedBackgroundWork Create() => new(
        _runner,
        action =>
        {
            action();
            return Task.CompletedTask;
        },
        () => _retries++,
        _time,
        failure =>
        {
            _failures.Add(failure);
            return Task.CompletedTask;
        });

    [Fact]
    public void TryStart_ShouldApplyTheResult_OnlyWhenTheWorkEnds()
    {
        var work = Create();

        Assert.True(work.TryStart(() => "first", _applied.Add));

        // The caller got control back while the work is still running.
        Assert.True(work.IsRunning);
        Assert.Empty(_applied);

        _runner.Release();

        Assert.False(work.IsRunning);
        Assert.Equal(["first"], _applied);
        Assert.Equal(0, _retries);
    }

    /// <summary>However many requests come while one runs, only "another is needed" is remembered: one retry when it ends, and the pane asks again with the state of that time.</summary>
    [Fact]
    public void TryStart_ShouldRememberOnlyThatAnotherIsNeeded_WhileOneIsRunning()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);

        Assert.False(work.TryStart(() => "second", _applied.Add));
        Assert.False(work.TryStart(() => "third", _applied.Add));
        Assert.True(work.IsWaiting);
        Assert.Equal(1, _runner.StartedCount);

        _runner.Release();

        Assert.Equal(["first"], _applied);
        Assert.Equal(1, _retries);
    }

    /// <summary>The next one waits for twice the duration of the previous one after it ended, so the work takes at most a third of one core.</summary>
    [Fact]
    public void TryStart_ShouldWaitTwiceTheLastDuration_BeforeTheNextOne()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _runner.Release();

        _time.Advance(TimeSpan.FromMilliseconds(399));
        Assert.False(work.TryStart(() => "early", _applied.Add));
        Assert.True(work.IsWaiting);
        Assert.Equal(0, _retries);

        // The wait ends: the pane is asked to request again, and this time it starts.
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, _retries);
        Assert.True(work.TryStart(() => "second", _applied.Add));
        Assert.False(work.IsWaiting);
    }

    /// <summary>Requests during the pacing wait do not add timers: one retry when the wait ends.</summary>
    [Fact]
    public void TryStart_ShouldRetryOnce_HoweverManyRequestsCameDuringTheWait()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        _runner.Release();

        work.TryStart(() => "a", _applied.Add);
        work.TryStart(() => "b", _applied.Add);
        work.TryStart(() => "c", _applied.Add);
        _time.Advance(TimeSpan.FromMilliseconds(200));

        Assert.Equal(1, _retries);
    }

    [Fact]
    public void TryStart_ShouldNotWaitForThePacing_WhenAPersonIsWaiting()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _runner.Release();

        Assert.True(work.TryStart(() => "operation", _applied.Add, isUrgent: true));
    }

    /// <summary>An operation that came while a run was going starts as soon as that run ends, even though the request then comes from the retry without the urgent mark.</summary>
    [Fact]
    public void TryStart_ShouldKeepARequestUrgent_WhenItHadToWaitForTheRunningOne()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);
        Assert.False(work.TryStart(() => "operation", _applied.Add, isUrgent: true));
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _runner.Release();
        Assert.Equal(1, _retries);

        Assert.True(work.TryStart(() => "operation, asked again", _applied.Add));

        // Urgency is used up by that start: the next request is paced again.
        _time.Advance(TimeSpan.FromMilliseconds(50));
        _runner.Release();
        Assert.False(work.TryStart(() => "next", _applied.Add));
    }

    /// <summary>A failed run is reported and releases the slot (the pane does not stay stuck with "running").</summary>
    [Fact]
    public void TryStart_ShouldReportAFailure_AndAcceptTheNextRequest()
    {
        var work = Create();
        work.TryStart<string>(() => throw new InvalidOperationException("build failed"), _applied.Add);

        _runner.Release();

        Assert.Equal("build failed", Assert.Single(_failures).Message);
        Assert.Empty(_applied);
        Assert.False(work.IsRunning);
        Assert.True(work.TryStart(() => "after", _applied.Add));
    }

    [Fact]
    public void TryStart_ShouldReportAFailure_OfApplyingTheResult()
    {
        var work = Create();
        work.TryStart(() => "first", _ => throw new InvalidOperationException("apply failed"));

        _runner.Release();

        Assert.Equal("apply failed", Assert.Single(_failures).Message);
        Assert.False(work.IsRunning);
    }

    /// <summary>After the pane is disposed, a run that was going ends without touching the pane, and nothing starts.</summary>
    [Fact]
    public void Stop_ShouldDropTheResultOfTheRunningOne_AndStartNothing()
    {
        var work = Create();
        work.TryStart(() => "first", _applied.Add);
        work.TryStart(() => "second", _applied.Add);

        work.Stop();
        _runner.Release();

        Assert.Empty(_applied);
        Assert.Equal(0, _retries);
        Assert.False(work.TryStart(() => "after", _applied.Add));
    }
}

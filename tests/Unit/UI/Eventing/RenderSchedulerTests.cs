using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.UI.Eventing;

namespace RealtimeDebugger.Tests.Unit.UI.Eventing;

/// <summary>The rule that coalesces change notifications into one re-render per renderer pass.</summary>
public sealed class RenderSchedulerTests
{
    /// <summary>With N runs, N notifications come every tick. Only one of them needs to request a render (rendering reads the latest of the store).</summary>
    [Fact]
    public void Request_ShouldScheduleOnce_UntilTheRenderRuns()
    {
        var queue = new List<Action>();
        var renders = 0;
        var scheduler = new RenderScheduler(action => { queue.Add(action); return Task.CompletedTask; }, () => renders++, NullLogger.Instance);

        scheduler.Request();
        scheduler.Request();
        scheduler.Request();

        Assert.Single(queue);

        queue[0]();

        Assert.Equal(1, renders);
    }

    [Fact]
    public void Request_ShouldScheduleAgain_AfterTheRenderRan()
    {
        var queue = new List<Action>();
        var scheduler = new RenderScheduler(action => { queue.Add(action); return Task.CompletedTask; }, () => { }, NullLogger.Instance);

        scheduler.Request();
        queue[0]();
        scheduler.Request();

        Assert.Equal(2, queue.Count);
    }

    /// <summary>A notification that arrives during rendering leads to the next pass (because accepting requests resumes before rendering).</summary>
    [Fact]
    public void Request_DuringRender_ShouldScheduleTheNextRender()
    {
        var queue = new List<Action>();
        RenderScheduler scheduler = null!;
        scheduler = new RenderScheduler(action => { queue.Add(action); return Task.CompletedTask; }, () => scheduler.Request(), NullLogger.Instance);

        scheduler.Request();
        queue[0]();

        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void Stop_ShouldSuppressPendingAndFutureRenders()
    {
        var queue = new List<Action>();
        var renders = 0;
        var scheduler = new RenderScheduler(action => { queue.Add(action); return Task.CompletedTask; }, () => renders++, NullLogger.Instance);

        scheduler.Request();
        scheduler.Stop();
        queue[0]();
        scheduler.Request();

        Assert.Equal(0, renders);
        Assert.Single(queue);
    }

    /// <summary>A render failure stays in the log, and never spreads to the requesting side (the observation thread) or to the next request.</summary>
    [Fact]
    public void Run_ShouldSwallowRenderFailure_AndAcceptTheNextRequest()
    {
        var queue = new List<Action>();
        var scheduler = new RenderScheduler(
            action => { queue.Add(action); return Task.CompletedTask; },
            () => throw new InvalidOperationException("render failed"),
            NullLogger.Instance);

        scheduler.Request();
        queue[0]();
        scheduler.Request();

        Assert.Equal(2, queue.Count);
    }

    /// <summary>If there is an error boundary callback, the render failure is passed to it (the boundary around the pane replaces the content with a notice bar. Never stay silent with an old display). The next request is accepted too.</summary>
    [Fact]
    public void Run_ShouldHandRenderFailure_ToTheBoundary()
    {
        var queue = new List<Action>();
        var reported = new List<Exception>();
        var scheduler = new RenderScheduler(
            action => { queue.Add(action); return Task.CompletedTask; },
            () => throw new InvalidOperationException("render failed"),
            NullLogger.Instance,
            ex => { reported.Add(ex); return Task.CompletedTask; });

        scheduler.Request();
        queue[0]();
        scheduler.Request();

        Assert.Equal("render failed", Assert.Single(reported).Message);
        Assert.Equal(2, queue.Count);
    }
}

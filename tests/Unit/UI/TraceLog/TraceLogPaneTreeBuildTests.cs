using Bunit;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.TraceLog.TraceLogPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>
/// The tree of the Trace Log is built off the renderer and swapped in when done (building it reads every retained record, so on the renderer it would stop every pane).
/// The build is held here for as long as each test needs, to look at the pane while "a build is running".
/// </summary>
public sealed class TraceLogPaneTreeBuildTests
{
    private static readonly ObservationChange Tick = new(ObservationChangeKind.Tick, RunId);

    /// <summary>
    /// While a build runs, the pane keeps the rows it had, and notifications are only remembered: they neither wait for the build nor start another.
    /// When it ends, one more build follows, with the window of that time (the windows in between are skipped).
    /// </summary>
    [Fact]
    public void Tree_ShouldKeepTheRowsShown_WhileABuildRuns_AndThenBuildOnceMoreWithTheLatestWindow()
    {
        var runner = new HeldBackgroundRunner();
        using var context = CreateContext(out var store, out var focus, runner);
        store.Add(Run());
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();

        // The first tree is not there yet. "No trace events" would be wrong, so nothing is said.
        Assert.Equal("0", RowCount(cut));
        Assert.Empty(cut.FindAll(".empty-state"));
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal("1", RowCount(cut)), UnitTimeouts.Hang);

        window.Add(Record(101, Hit(0)));
        store.Raise(Tick);
        cut.WaitForAssertion(() => Assert.Equal(2, runner.StartedCount), UnitTimeouts.Hang);
        window.Add(Record(102, Hit(0)));
        store.Raise(Tick);
        window.Add(Record(103, Hit(0)));
        store.Raise(Tick);

        // The pane went on rendering through the three notifications (the order choice answers), with the rows of the tree it has.
        cut.WaitForAssertion(() => Assert.Equal("tree", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-order")), UnitTimeouts.Hang);
        Assert.Equal("1", RowCount(cut));
        Assert.Equal(2, runner.StartedCount);

        // The held build read the window of when it started (up to tick 101). The next one reads up to 103: tick 102 alone was never built.
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal("2", RowCount(cut)), UnitTimeouts.Hang);
        cut.WaitForAssertion(() => Assert.Equal(3, runner.StartedCount), UnitTimeouts.Hang);
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal("4", RowCount(cut)), UnitTimeouts.Hang);
        Assert.Equal(3, runner.StartedCount);
    }

    /// <summary>A build that started before the filter changed is not shown when it ends (it would show rows the filter leaves out); the build for the new filter follows at once.</summary>
    [Fact]
    public void Tree_ShouldDropABuild_ThatStartedBeforeTheFilterChanged()
    {
        var runner = new HeldBackgroundRunner();
        using var context = CreateContext(out var store, out var focus, runner);
        store.Add(Run());
        var window = new List<TraceTickRecord> { Record(100, Hit(0), Hit(1)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal(["0", "1"], StatementIds(cut)), UnitTimeouts.Hang);

        window.Add(Record(101, Hit(0), Hit(1)));
        store.Raise(Tick);
        cut.WaitForAssertion(() => Assert.Equal(2, runner.StartedCount), UnitTimeouts.Hang);
        cut.Find("[data-crumbs=place] [data-crumb=file]").Click();

        // The unfiltered build ends: its rows are not shown.
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal(3, runner.StartedCount), UnitTimeouts.Hang);
        Assert.Empty(StatementIds(cut));

        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal(["0", "0"], StatementIds(cut)), UnitTimeouts.Hang);
    }

    /// <summary>
    /// When the tree swapped in is already a second old and a newer one is waiting, the bar says that the tree is behind. The mark goes when a tree arrives with nothing waiting behind it.
    /// </summary>
    [Fact]
    public void Tree_ShouldTellThatItIsBehind_WhileBuildsTakeLongerThanTheRecordsArrive()
    {
        var (runner, time) = (new HeldBackgroundRunner(), new ManualTimeProvider());
        using var context = CreateContext(out var store, out var focus, runner, time);
        store.Add(Run());
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal("1", RowCount(cut)), UnitTimeouts.Hang);
        Assert.Equal("false", Behind(cut));

        window.Add(Record(101, Hit(0)));
        store.Raise(Tick);
        cut.WaitForAssertion(() => Assert.Equal(2, runner.StartedCount), UnitTimeouts.Hang);
        time.Advance(TimeSpan.FromMilliseconds(1200));
        window.Add(Record(102, Hit(0)));
        store.Raise(Tick);
        runner.Release();

        cut.WaitForAssertion(() => Assert.Equal("true", Behind(cut)), UnitTimeouts.Hang);
        Assert.Equal("Updating…", cut.Find(".trace-log-behind").TextContent);
        Assert.NotNull(cut.Find(".trace-log-behind [data-pending-mark]"));
        Assert.Equal("2", RowCount(cut));

        // The next build waits for the pacing (twice the 1.2 seconds), then runs and catches up.
        Assert.Equal(2, runner.StartedCount);
        time.Advance(TimeSpan.FromMilliseconds(2400));
        cut.WaitForAssertion(() => Assert.Equal(3, runner.StartedCount), UnitTimeouts.Hang);
        runner.Release();
        cut.WaitForAssertion(() => Assert.Equal("false", Behind(cut)), UnitTimeouts.Hang);
        Assert.Equal("3", RowCount(cut));
        Assert.Empty(cut.FindAll(".trace-log-behind"));
    }

    private static string? RowCount(IRenderedComponent<TraceLogPane> cut) => cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count");

    private static string? Behind(IRenderedComponent<TraceLogPane> cut) => cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-tree-behind");

    private static IEnumerable<string?> StatementIds(IRenderedComponent<TraceLogPane> cut) =>
        cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id"));
}

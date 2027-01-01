using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>The rules that turn screen operations into rewrites of a row (shared by the gutter, the Watch Expression operations of Values, and the list of the observation sets).</summary>
public sealed class RowEditsTests
{
    private const string Key = "src/App";

    private static readonly TraceIntent Off = new(Enabled: false, []);

    [Fact]
    public void ReplaceExpression_ShouldKeepThePosition_AndTheRestOfTheRow()
    {
        var row = Row(Key, 4, "a", "b", "c") with { Wait = TimeSpan.FromMilliseconds(5) };

        var replaced = RowEdits.ReplaceExpression(row, "b", "x")!;

        Assert.Equal(["a", "x", "c"], replaced.Expressions);
        Assert.Equal(row with { Trace = replaced.Trace }, replaced);
        Assert.True(replaced.IsTracing);
    }

    [Fact]
    public void ReplaceExpression_ShouldOnlyRemove_WhenTheReplacementIsAlreadyThere()
    {
        var row = Row(Key, 4, "a", "b");

        Assert.Equal(["b"], RowEdits.ReplaceExpression(row, "a", "b")!.Expressions);
        Assert.Same(row, RowEdits.ReplaceExpression(row, "missing", "x"));
    }

    [Fact]
    public void RemoveWait_ShouldTakeTheWaitAway_AndKeepTheRest()
    {
        var waiting = Row(Key, 4, "x") with { Wait = TimeSpan.FromMilliseconds(250) };

        Assert.Equal(waiting with { Wait = null }, RowEdits.RemoveWait(waiting));
        Assert.Null(RowEdits.RemoveWait(null));
    }

    [Fact]
    public void RemoveWait_ShouldRemoveTheRow_WhenNothingIsLeft()
    {
        Assert.Null(RowEdits.RemoveWait(WaitRow(Key, 4, Timeout.InfiniteTimeSpan)));
        // If a note remains, the row remains.
        Assert.NotNull(RowEdits.RemoveWait(WaitRow(Key, 4, Timeout.InfiniteTimeSpan) with { Note = "n" }));
    }

    [Fact]
    public void StartTrace_ShouldCreateATracingRowWithoutAnAnchor_WhenTheRowIsMissing()
    {
        var row = RowEdits.StartTrace(null, Key, 4);

        // DebuggerHost adds the Statement Anchor from the connected build.
        Assert.Equal((Key, 4, true, (TimeSpan?)null), (row.ProjectStableKey, row.StatementId, row.IsTracing, row.Wait));
        Assert.Empty(row.Expressions);
        Assert.Null(row.Anchor);
    }

    [Fact]
    public void StartTrace_ShouldSwitchOnASwitchedOffTrace_AndKeepTheRest()
    {
        var off = Row(Key, 4, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false }, Wait = TimeSpan.FromMilliseconds(5), Note = "n" };

        var started = RowEdits.StartTrace(off, Key, 4);

        Assert.True(started.IsTracing);
        Assert.Equal(["x"], started.Expressions);
        Assert.Equal((off.Wait, off.Note), (started.Wait, started.Note));
    }

    [Fact]
    public void StartTrace_ShouldPutATrace_OnARowWithoutOne()
    {
        var waitOnly = WaitRow(Key, 4, Timeout.InfiniteTimeSpan);

        var started = RowEdits.StartTrace(waitOnly, Key, 4);

        Assert.Equal(waitOnly with { Trace = TraceIntent.On }, started);
    }

    [Fact]
    public void ToggleTrace_ShouldPutATracingRow_WhenTheRowIsMissing()
    {
        var row = RowEdits.ToggleTrace(null, Key, 4);

        Assert.NotNull(row);
        Assert.Equal((Key, 4, true, (TimeSpan?)null), (row.ProjectStableKey, row.StatementId, row.IsTracing, row.Wait));
        Assert.Empty(row.Expressions);
    }

    /// <summary>If there is a value recording, it is removed whether on or off (together with its expressions). The wait and note remain.</summary>
    [Fact]
    public void ToggleTrace_ShouldTakeTheTraceAway_AndKeepTheWaitAndTheNote()
    {
        var on = Row(Key, 4, "x") with { Wait = TimeSpan.FromMilliseconds(5), Note = "n" };
        var off = on with { Trace = TraceIntent.Of("x") with { Enabled = false } };

        Assert.Equal(on with { Trace = null }, RowEdits.ToggleTrace(on, Key, 4));
        Assert.Equal(on with { Trace = null }, RowEdits.ToggleTrace(off, Key, 4));
        Assert.Equal(Row(Key, 4) with { Trace = null, Note = "n" }, RowEdits.ToggleTrace(Row(Key, 4) with { Note = "n" }, Key, 4));
    }

    [Fact]
    public void ToggleTrace_ShouldRemoveTheRow_WhenNothingElseIsLeft()
    {
        Assert.Null(RowEdits.ToggleTrace(Row(Key, 4), Key, 4));
        // Expressions are removed together with the value recording, so the row disappears even if it has expressions.
        Assert.Null(RowEdits.ToggleTrace(Row(Key, 4, "x"), Key, 4));
    }

    [Fact]
    public void ToggleTraceEnabled_ShouldSwitchOnAndOff_KeepingTheExpressions()
    {
        var on = Row(Key, 4, "x");

        var off = RowEdits.ToggleTraceEnabled(on)!;
        Assert.False(off.IsTracing);
        Assert.Equal(["x"], off.Expressions);
        // The row does not disappear when off (an off row with nothing else also remains).
        Assert.NotNull(RowEdits.ToggleTraceEnabled(Row(Key, 4)));

        Assert.True(RowEdits.ToggleTraceEnabled(off)!.IsTracing);
    }

    [Fact]
    public void ToggleTraceEnabled_ShouldChangeNothing_WithoutATrace()
    {
        var waitOnly = WaitRow(Key, 4, Timeout.InfiniteTimeSpan);

        Assert.Same(waitOnly, RowEdits.ToggleTraceEnabled(waitOnly));
        Assert.Null(RowEdits.ToggleTraceEnabled(null));
    }

    [Fact]
    public void SetRecordLocals_ShouldSwitchLocalsOnly_KeepingTheExpressionsAndTheOnOff()
    {
        var on = Row(Key, 4, "x");

        var skipped = RowEdits.SetRecordLocals(on, recordLocals: false)!;
        Assert.Equal((false, true), (skipped.Trace!.RecordLocals, skipped.IsTracing));
        Assert.Equal(["x"], skipped.Expressions);

        Assert.True(RowEdits.SetRecordLocals(skipped, recordLocals: true)!.Trace!.RecordLocals);

        var waitOnly = WaitRow(Key, 4, Timeout.InfiniteTimeSpan);
        Assert.Same(waitOnly, RowEdits.SetRecordLocals(waitOnly, recordLocals: false));
        Assert.Null(RowEdits.SetRecordLocals(null, recordLocals: false));
    }

    [Fact]
    public void ToggleWait_ShouldPutTheInitialWaitOnANonTracingRow_WhenTheRowIsMissing()
    {
        var row = RowEdits.ToggleWait(null, Key, 4);

        Assert.NotNull(row);
        Assert.Equal((Key, 4, (TraceIntent?)null, (TimeSpan?)TimeSpan.FromMilliseconds(500)), (row.ProjectStableKey, row.StatementId, row.Trace, row.Wait));
    }

    [Fact]
    public void ToggleWait_ShouldPutTheInitialWait_AndKeepTheRest_WhenTheRowHasNoWait()
    {
        var row = Row(Key, 4, "x");

        Assert.Equal(row with { Wait = TimeSpan.FromMilliseconds(500) }, RowEdits.ToggleWait(row, Key, 4));
    }

    [Fact]
    public void ToggleWait_ShouldTakeTheWaitAway_WhenTheRowHasOne()
    {
        // A wait is place ⇄ remove (there is no on / off).
        var tracing = Row(Key, 4) with { Wait = TimeSpan.FromMilliseconds(250) };

        Assert.Equal(tracing with { Wait = null }, RowEdits.ToggleWait(tracing, Key, 4));
        // A row with only a wait has nothing left once it is removed, so it disappears.
        Assert.Null(RowEdits.ToggleWait(WaitRow(Key, 4, Timeout.InfiniteTimeSpan), Key, 4));
    }

    [Fact]
    public void SetWait_ShouldReplaceTheLength()
    {
        var waiting = Row(Key, 4) with { Wait = TimeSpan.FromMilliseconds(250) };

        Assert.Equal(waiting with { Wait = TimeSpan.FromMilliseconds(700) }, RowEdits.SetWait(waiting, Key, 4, TimeSpan.FromMilliseconds(700)));
    }

    [Fact]
    public void SetWait_ShouldCreateANonTracingRow_WhenTheRowIsMissing()
    {
        var row = RowEdits.SetWait(null, Key, 4, Timeout.InfiniteTimeSpan);

        Assert.Equal(((TraceIntent?)null, (TimeSpan?)Timeout.InfiniteTimeSpan), (row.Trace, row.Wait));
    }

    [Fact]
    public void SetWait_ShouldKeepTheTraceOfAnExistingRow()
    {
        var row = Row(Key, 4, "x");

        Assert.Equal(row with { Wait = TimeSpan.FromMilliseconds(250) }, RowEdits.SetWait(row, Key, 4, TimeSpan.FromMilliseconds(250)));
    }

    [Fact]
    public void SetNote_ShouldTrimTheNote_AndKeepTheRestOfTheRow()
    {
        var row = Row(Key, 4, "x") with { Wait = Timeout.InfiniteTimeSpan };

        Assert.Equal(row with { Note = "order arrives" }, RowEdits.SetNote(row, "  order arrives "));
        Assert.Null(RowEdits.SetNote(null, "n"));
    }

    [Fact]
    public void SetNote_ShouldRemoveTheNote_WhenEmpty_AndRemoveARowLeftWithNothing()
    {
        var tracing = Row(Key, 4) with { Note = "n" };
        var noteOnly = Row(Key, 4) with { Trace = null, Note = "n" };
        var off = Row(Key, 4) with { Trace = Off, Note = "n" };

        Assert.Equal(tracing with { Note = null }, RowEdits.SetNote(tracing, " "));
        Assert.Null(RowEdits.SetNote(noteOnly, string.Empty));
        // An off value recording counts as remaining content.
        Assert.Equal(off with { Note = null }, RowEdits.SetNote(off, string.Empty));
    }

    [Fact]
    public void AddExpression_ShouldCreateATracingRow_WhenTheRowIsMissing()
    {
        var row = RowEdits.AddExpression(null, Key, 4, "order.Total");

        Assert.True(row.IsTracing);
        Assert.Equal(["order.Total"], row.Expressions);
    }

    [Fact]
    public void AddExpression_ShouldAppend_SwitchTheTraceOn_AndNotDuplicate()
    {
        var off = WaitRow(Key, 4, Timeout.InfiniteTimeSpan) with { Trace = TraceIntent.Of("a") with { Enabled = false } };

        var added = RowEdits.AddExpression(off, Key, 4, "b");
        var again = RowEdits.AddExpression(added, Key, 4, "b");

        Assert.True(added.IsTracing);
        Assert.Equal(["a", "b"], added.Expressions);
        Assert.Equal(Timeout.InfiniteTimeSpan, added.Wait);
        Assert.Same(added.Trace!.WatchExpressions, again.Trace!.WatchExpressions);
    }

    /// <summary>When expressions are added, edited, or removed on screen, the extents and Step Limits are kept (an added expression has the default extent).</summary>
    [Fact]
    public void ExpressionEdits_ShouldKeepTheExtentOfEachWatchExpression()
    {
        var lines = new WatchExpression("order.Lines", Depth: 1, Elements: 10, Steps: 500);
        var row = Row(Key, 4) with { Trace = new TraceIntent(Enabled: true, [lines, new WatchExpression("order.Total", Chars: 4_000)]) };

        var added = RowEdits.AddExpression(row, Key, 4, "order.Id");
        var replaced = RowEdits.ReplaceExpression(row, "order.Lines", "order.Items")!;
        var removed = RowEdits.RemoveExpression(row, "order.Total")!;

        Assert.Equal([lines, new WatchExpression("order.Total", Chars: 4_000), new WatchExpression("order.Id")], added.Trace!.WatchExpressions);
        Assert.Equal([lines with { Expression = "order.Items" }, new WatchExpression("order.Total", Chars: 4_000)], replaced.Trace!.WatchExpressions);
        Assert.Equal([lines], removed.Trace!.WatchExpressions);
    }

    /// <summary>The extent popover: replaces only the 3 numbers of that expression, and keeps the Step Limit, the order, and the other expressions. Numbers equal to the default are not held (returning to the default leaves only the summary).</summary>
    [Fact]
    public void SetExtent_ShouldReplaceTheThreeNumbers_AndKeepStepsAndTheRest()
    {
        var lines = new WatchExpression("order.Lines", Depth: 1, Elements: 10, Steps: 500);
        var total = new WatchExpression("order.Total");
        var row = Row(Key, 4) with { Trace = new TraceIntent(Enabled: true, [lines, total]) };

        var more = RowEdits.SetExtent(row, "order.Total", new WatchExpressionExtent(Depth: 2, Elements: 100, Chars: 4_000))!;
        var back = RowEdits.SetExtent(row, "order.Lines", new WatchExpressionExtent(Depth: 0, Elements: null, Chars: 256))!;

        Assert.Equal([lines, new WatchExpression("order.Total", Depth: 2, Elements: 100, Chars: 4_000)], more.Trace!.WatchExpressions);
        Assert.Equal([new WatchExpression("order.Lines", Steps: 500), total], back.Trace!.WatchExpressions);
        Assert.True(back.Trace.WatchExpressions[0].HasDefaultExtent);
        Assert.Same(row, RowEdits.SetExtent(row, "missing", WatchExpressionExtent.SummaryOnly));
    }

    [Fact]
    public void AddExpression_ShouldPutATrace_OnAWaitOnlyRow()
    {
        var added = RowEdits.AddExpression(WaitRow(Key, 4, Timeout.InfiniteTimeSpan), Key, 4, "a");

        Assert.True(added.IsTracing);
        Assert.Equal(["a"], added.Expressions);
        Assert.Equal(Timeout.InfiniteTimeSpan, added.Wait);
    }

    [Fact]
    public void RemoveExpression_ShouldKeepTheTrace()
    {
        var row = Row(Key, 4, "a", "b");

        Assert.Equal(["b"], RowEdits.RemoveExpression(row, "a")!.Expressions);
        var emptied = RowEdits.RemoveExpression(Row(Key, 4, "a"), "a")!;
        Assert.Empty(emptied.Expressions);
        Assert.True(emptied.IsTracing);
        Assert.Null(RowEdits.RemoveExpression(null, "a"));
    }

    /// <summary>An off value recording remains even when it has no expressions left (being off does not make the row disappear).</summary>
    [Fact]
    public void RemoveExpression_ShouldKeepASwitchedOffTrace_WhenNoExpressionIsLeft()
    {
        var off = Row(Key, 4) with { Trace = TraceIntent.Of("a") with { Enabled = false } };

        var removed = RowEdits.RemoveExpression(off, "a")!;

        Assert.False(removed.IsTracing);
        Assert.NotNull(removed.Trace);
        Assert.Empty(removed.Expressions);
    }
}

using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The rules for clicks on the gutter marks (value recording, wait): how the target statement is decided, and the rewrite of the row of the current set (T places / removes the value recording, W the wait).</summary>
public sealed class GutterToggleTests
{
    private const string Key = "src/App";

    /// <summary>Of the statements starting on the line, the selected statement if it is among them. Otherwise the first one.</summary>
    [Fact]
    public void TargetStatement_ShouldPreferSelected_WhenItStartsOnTheLine()
    {
        Assert.Equal(7, GutterToggle.TargetStatement([4, 7], currentStatementId: 7));
        Assert.Equal(4, GutterToggle.TargetStatement([4, 7], currentStatementId: 9));
        Assert.Equal(4, GutterToggle.TargetStatement([4, 7], currentStatementId: null));
        Assert.Null(GutterToggle.TargetStatement([], currentStatementId: 4));
    }

    /// <summary>Creates the row if there is none. T makes a row that records, W a row with the initial wait (500 ms) that does not record.</summary>
    [Fact]
    public void Edit_ShouldCreateTheRow_WhenTheSetHasNoRowForTheStatement()
    {
        var trace = GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(null);
        var wait = GutterToggle.Edit(ObservationConfigurationKind.WaitPoint, Key, 4)(null);

        Assert.Equal((Key, 4, true, (TimeSpan?)null), (trace!.ProjectStableKey, trace.StatementId, trace.IsTracing, trace.Wait));
        Assert.Equal((Key, 4, (TraceIntent?)null, (TimeSpan?)TimeSpan.FromMilliseconds(500)), (wait!.ProjectStableKey, wait.StatementId, wait.Trace, wait.Wait));
    }

    /// <summary>T places ⇄ removes the value recording. A row left with nothing disappears.</summary>
    [Fact]
    public void Edit_ShouldPutAndTakeAwayTheTrace()
    {
        var withNote = Row(Key, 4) with { Note = "n" };

        var removed = GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(withNote);
        Assert.Equal(withNote with { Trace = null }, removed);
        Assert.Equal(withNote with { Trace = TraceIntent.On }, GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(removed));
        Assert.Null(GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(Row(Key, 4)));
    }

    /// <summary>
    /// Confirms before requesting only when removing a value recording that has expressions (returns the number of expressions). There is no confirmation for the wait slot, when placing, or for a value recording without expressions.
    /// If a removal requested without confirmation hits a row that has expressions inside the gate (an expression was added before the screen knew), the row is not changed (never silently remove expressions).
    /// </summary>
    [Fact]
    public void ExpressionsToConfirm_ShouldCountTheExpressions_OnlyWhenATraceWithExpressionsIsTakenAway()
    {
        var withExpressions = Row(Key, 4, "user.Name", "user.Id") with { Wait = Timeout.InfiniteTimeSpan };

        Assert.Equal(2, GutterToggle.ExpressionsToConfirm(ObservationConfigurationKind.Tracepoint, withExpressions));
        Assert.Null(GutterToggle.ExpressionsToConfirm(ObservationConfigurationKind.WaitPoint, withExpressions));
        Assert.Null(GutterToggle.ExpressionsToConfirm(ObservationConfigurationKind.Tracepoint, Row(Key, 4)));
        Assert.Null(GutterToggle.ExpressionsToConfirm(ObservationConfigurationKind.Tracepoint, WaitRow(Key, 4, Timeout.InfiniteTimeSpan)));
        Assert.Null(GutterToggle.ExpressionsToConfirm(ObservationConfigurationKind.Tracepoint, null));
        Assert.Same(withExpressions, GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(withExpressions));
    }

    /// <summary>The kinds are independent. W looks only at the wait: places one with the initial length if there is none, and removes it if there is one (the recording does not change).</summary>
    [Fact]
    public void Edit_ShouldToggleOnlyTheWait_ForW()
    {
        var tracing = Row(Key, 4, "x");

        var waiting = GutterToggle.Edit(ObservationConfigurationKind.WaitPoint, Key, 4)(tracing);
        Assert.Equal(tracing with { Wait = TimeSpan.FromMilliseconds(500) }, waiting);
        Assert.Equal(tracing, GutterToggle.Edit(ObservationConfigurationKind.WaitPoint, Key, 4)(waiting));
        // Even on a row with a wait, T does not touch the wait (it only places the value recording).
        Assert.Equal(WaitRow(Key, 4, Timeout.InfiniteTimeSpan) with { Trace = TraceIntent.On }, GutterToggle.Edit(ObservationConfigurationKind.Tracepoint, Key, 4)(WaitRow(Key, 4, Timeout.InfiniteTimeSpan)));
    }

    /// <summary>
    /// If a row pointing to the same Statement Start (get and init of a record) already exists, that row is rewritten (creating a second one makes both Invalid).
    /// If the target statement has a row, that one; if the Statement Start has no row, the target statement.
    /// </summary>
    [Fact]
    public void RowStatement_ShouldReuseTheRowOfTheStart()
    {
        // 0 = get, 1 = init (start at the same place), 2 = another statement
        var statementStarts = StatementStarts.Build(InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("X.cs", [InstrumentationMapFactory.Method("X.M()")])],
            statements:
            [
                InstrumentationMapFactory.Statement(startLine: 2, startColumn: 5, endColumn: 11),
                InstrumentationMapFactory.Statement(startLine: 2, startColumn: 5, endColumn: 11),
                InstrumentationMapFactory.Statement(startLine: 3, startColumn: 5, endColumn: 11),
            ]));
        var initRow = new Dictionary<int, ObservationSetRow> { [1] = Row(Key, 1) };

        Assert.Equal(1, GutterToggle.RowStatement(0, statementStarts, initRow));
        Assert.Equal(1, GutterToggle.RowStatement(1, statementStarts, initRow));
        Assert.Equal(2, GutterToggle.RowStatement(2, statementStarts, initRow));
        Assert.Equal(0, GutterToggle.RowStatement(0, statementStarts, new Dictionary<int, ObservationSetRow>()));
    }

    [Fact]
    public void Edit_ShouldLeaveRowUnchanged_WhenKindIsNotOnGutter()
    {
        var row = Row(Key, 4);

        Assert.Same(row, GutterToggle.Edit(ObservationConfigurationKind.WatchExpression, Key, 4)(row));
        Assert.Null(GutterToggle.Edit(ObservationConfigurationKind.WatchExpression, Key, 4)(null));
    }
}

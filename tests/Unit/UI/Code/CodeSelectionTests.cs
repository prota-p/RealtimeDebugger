using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The rule that decides the next focused statement from a click (selects the innermost, and goes outward on another click. Statements with the same start are 1 step).</summary>
public sealed class CodeSelectionTests
{
    // A different line per statement (any 2 have different starts).
    private static readonly StatementStarts Separate = StartsAt([.. Enumerable.Range(1, 50).Select(line => (line, 1))]);

    [Fact]
    public void NextOnClick_ShouldPickInnermost_WhenNothingIsSelected()
    {
        Assert.Equal(7, CodeSelection.NextOnClick([7, 3], currentStatementId: null, Separate));
    }

    [Fact]
    public void NextOnClick_ShouldToggleOutward_WhenInnerIsAlreadySelected()
    {
        Assert.Equal(3, CodeSelection.NextOnClick([7, 3], currentStatementId: 7, Separate));
    }

    /// <summary>After reaching the outermost, returns to the innermost (if it stopped at the outer one, there would be no way to reselect the inner one by clicks alone).</summary>
    [Fact]
    public void NextOnClick_ShouldWrapToInnermost_AfterOutermost()
    {
        Assert.Equal(7, CodeSelection.NextOnClick([7, 3], currentStatementId: 3, Separate));
    }

    [Fact]
    public void NextOnClick_ShouldPickInnermost_WhenSelectionIsElsewhere()
    {
        Assert.Equal(7, CodeSelection.NextOnClick([7, 3], currentStatementId: 42, Separate));
    }

    /// <summary>A click outside any statement does not change the Focus (a mistaken click does not clear the selection).</summary>
    [Fact]
    public void NextOnClick_ShouldReturnNull_OutsideStatements()
    {
        Assert.Null(CodeSelection.NextOnClick([], currentStatementId: 7, Separate));
    }

    /// <summary>
    /// Statements with the same start (get and init of a record) are passed in 1 step: not get → init → primary ctor, but start → primary ctor.
    /// Whichever statement of the start is selected (such as init selected through the Control API), the next is the outer one.
    /// </summary>
    [Fact]
    public void NextOnClick_ShouldPassThroughOneStartInOneStep()
    {
        // 0 = primary ctor (1:15), 1 = get, 2 = init (both 2:5). The chain is get, init, primary ctor from the innermost
        var statementStarts = StartsAt((1, 15), (2, 5), (2, 5));

        Assert.Equal(1, CodeSelection.NextOnClick([1, 2, 0], currentStatementId: null, statementStarts));
        Assert.Equal(0, CodeSelection.NextOnClick([1, 2, 0], currentStatementId: 1, statementStarts));
        Assert.Equal(0, CodeSelection.NextOnClick([1, 2, 0], currentStatementId: 2, statementStarts));
        Assert.Equal(1, CodeSelection.NextOnClick([1, 2, 0], currentStatementId: 0, statementStarts));
    }

    private static StatementStarts StartsAt(params (int Line, int Column)[] starts) =>
        StatementStarts.Build(InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("X.cs", [InstrumentationMapFactory.Method("X.M()")])],
            statements: [.. starts.Select(start => InstrumentationMapFactory.Statement(startLine: start.Line, startColumn: start.Column, endColumn: start.Column + 1))]));
}

using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using Bunit;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The inline latest values of Code (the Layer 2 overlay): expressions only, `no watch` for a hit without expressions, on/off, the character budget, allocation among several statements, and the DOM of the line part.</summary>
public sealed class CodeInlineValuesTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["a(); b();", "c();"];

    /// <summary>
    /// For every statement with a hit, only the expression values are shown, in the order placed (whether or not the statement is selected. Locals are not shown, nor included in the full text on hover).
    /// A statement whose hit has no expressions is a group without values (`no watch`).
    /// </summary>
    [Fact]
    public void BuildLine_ShouldShowOnlyExpressions_AndNoWatchForHitsWithoutExpressions()
    {
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "n.Length"))
            .WithLatestHit(0, [Node("n", "abc")], [Node("n.Length", "3")])
            .WithLatestValue(1, Node("m", "7"))
            .Build();

        var unselected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: null);
        var selected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        Assert.Equal(["n.Length=3"], Values(unselected, statementId: 0));
        Assert.Equal(("n.Length=3", false), (unselected.InlineValues[0].FullText, unselected.InlineValues[0].IsTruncated));
        Assert.Empty(Values(unselected, statementId: 1));
        Assert.Equal((false, true), (unselected.InlineValues[0].IsNoWatch, unselected.InlineValues[1].IsNoWatch));
        Assert.Equal(unselected.InlineValues, selected.InlineValues);
    }

    /// <summary>Nothing is shown for a statement without hits (`no watch` is the fact "it was hit but has no expressions", so it is not shown for a statement not yet hit).</summary>
    [Fact]
    public void BuildLine_ShouldShowNothing_ForStatementsWithoutHits()
    {
        var run = Line1WithTwoStatements()
            .WithLatestValue(0, Node("n", "abc"))
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: null);

        var group = Assert.Single(line.InlineValues);
        Assert.Equal((0, true), (group.StatementId, group.IsNoWatch));
    }

    /// <summary>An expression value at the right of the line is shown with the short type name if its summary is only a type name, and the order stays as placed (the hover has the full name).</summary>
    [Fact]
    public void BuildLine_ShouldShortenTypeNameOnlySummaries_InPlacedOrder()
    {
        var run = Line1WithTwoStatements()
            .WithLatestHit(
                0,
                [],
                [new VariableNode("item", "Shop.Domain.Item", "Shop.Domain.Item", VariableKind.Object, []), Node("n", "abc")])
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        Assert.Equal(["item=Item", "n=abc"], Values(line, statementId: 0));
        Assert.Equal("item=Shop.Domain.Item n=abc", line.InlineValues[0].FullText);
    }

    /// <summary>A Watch Expression rejected at compile is a node without a value, so it is not shown in the inline latest values (the mark belongs to Values).</summary>
    [Fact]
    public void BuildLine_ShouldOmitRejectedWatchExpressions()
    {
        var run = Line1WithTwoStatements()
            .WithBinding(
                ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(statementId: 0, expression: "bogus("),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "n.Length"))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(0, "bogus(", TraceValueExpressionCompilationStatus.ParseError, "unexpected end of expression"))
            .WithLatestHit(0, [Node("n", "abc")], [Node("n.Length", "3")])
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        Assert.Equal(["n.Length=3"], Values(line, statementId: 0));
        Assert.Equal("n.Length=3", line.InlineValues[0].FullText);
    }

    /// <summary>
    /// Expressions added and removed after the hit, in the same order as Values: those of the current intent in the order placed (one the hit was recorded without has the text for no value), then those only in the record.
    /// The full text on hover has all of them. A Recording has no intent, so it has only the record.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldShowHowTheHitDiffersFromTheCurrentSet()
    {
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(0, "order.Added"), UiProjectStateBuilder.Bound(0, "kept"))
            .WithLatestHit(0, [], [Node("removed", "1"), Node("kept", "2")])
            .Build();

        var live = Assert.Single(CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null, notRecordedValue: "—").InlineValues);
        var recording = Assert.Single(CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null, showIntent: false, notRecordedValue: "—").InlineValues);

        Assert.Equal(
            [
                new InlineValue("order.Added", "—", "order.Added", string.Empty, WatchGap.NotRecorded),
                new InlineValue("kept", "2", "kept", "2"),
                new InlineValue("removed", "1", "removed", "1", WatchGap.NotWatched),
            ],
            live.Values);
        Assert.Equal("order.Added=— kept=2 removed=1", live.FullText);
        Assert.Equal([new InlineValue("removed", "1", "removed", "1"), new InlineValue("kept", "2", "kept", "2")], recording.Values);
    }

    /// <summary>
    /// `no watch` is only for a hit without expressions of a statement without expressions in the current intent. If one was added after the hit, that expression is shown instead;
    /// if the statement has only a rejected expression, nothing is shown (there is no value, and `no watch` would be untrue). In a Recording the record alone decides.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldSayNoWatch_OnlyWhenTheCurrentSetHasNoExpressionsEither()
    {
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(0, "added"), UiProjectStateBuilder.Bound(1, "bogus("))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(1, "bogus(", TraceValueExpressionCompilationStatus.ParseError, "unexpected end of expression"))
            .WithLatestHit(0, [], [])
            .WithLatestHit(1, [], [])
            .Build();

        var live = Assert.Single(CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null, notRecordedValue: "—").InlineValues);
        var recording = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null, showIntent: false).InlineValues;

        Assert.Equal((0, false, "added=—"), (live.StatementId, live.IsNoWatch, live.FullText));
        Assert.Equal([true, true], recording.Select(group => group.IsNoWatch));
    }

    /// <summary>Expressions the hit was recorded without count toward the budget like the others (what does not fit is the `…` at the end).</summary>
    [Fact]
    public void BuildLine_ShouldCountNotRecordedExpressions_TowardTheBudget()
    {
        var first = new string('a', 30);
        var second = new string('b', 30);
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(0, first), UiProjectStateBuilder.Bound(0, second))
            .WithLatestHit(0, [], [])
            .Build();

        var group = Assert.Single(CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null, notRecordedValue: "—").InlineValues);

        Assert.Equal((first, true), (Assert.Single(group.Values).Expression, group.IsTruncated));
        Assert.Equal($"{first}=— {second}=—", group.FullText);
    }

    /// <summary>
    /// The line part exposes the difference from the current set as data-watch-gap on the value, and the hover of that value is the text of the group followed by the reason.
    /// A value without a difference has neither (the hover of the group applies).
    /// </summary>
    [Fact]
    public void CodeLineView_ShouldMarkValuesThatDifferFromTheCurrentSet()
    {
        using var context = new BunitContext();
        var line = new CodeLine(
            1,
            [new CodeSegment([new CodeToken("a();")], [], 0, false)],
            0,
            InlineValues:
            [
                new InlineValueGroup(
                    0,
                    [new InlineValue("added", "—", "added", string.Empty, WatchGap.NotRecorded), new InlineValue("kept", "2", "kept", "2"), new InlineValue("removed", "1", "removed", "1", WatchGap.NotWatched)],
                    IsTruncated: false, FullText: "all", TickSeq: 40, HitAt: DateTimeOffset.UnixEpoch),
            ]);

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, line)
            .Add(p => p.InlineTitle, group => $"{group.FullText} @{group.TickSeq}")
            .Add(p => p.WatchGapTitle, gap => $"reason {gap}"));

        Assert.Equal(
            [("notRecorded", "all @40\nreason NotRecorded"), (null, null), ("notWatched", "all @40\nreason NotWatched")],
            cut.FindAll(".inline-value").Select(value => (value.GetAttribute("data-watch-gap"), value.GetAttribute("title"))));
        Assert.Empty(cut.FindAll("[data-no-watch]"));
    }

    /// <summary>When Inline values is off, neither expression values nor `no watch` are shown.</summary>
    [Fact]
    public void BuildLine_ShouldShowNothing_WhenOff()
    {
        var run = Line1WithTwoStatements()
            .WithLatestHit(0, [], [Node("n", "1")])
            .WithLatestValue(1, Node("m", "2"))
            .Build();

        var off = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: 1, inlineValues: false);

        Assert.Empty(off.InlineValues);
    }

    /// <summary>Character budget: each statement gets at least 1 value, then the rest fill from the left; if they fit, no `…` is shown. The summary is cut at the limit, and the full text is kept for hover.</summary>
    [Fact]
    public void BuildLine_ShouldSplitBudget_GuaranteeingOneValuePerStatement()
    {
        var wide = new string('x', 40);
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(0, "a"), UiProjectStateBuilder.Bound(0, "b"), UiProjectStateBuilder.Bound(0, "c"),
                UiProjectStateBuilder.Bound(1, "d"), UiProjectStateBuilder.Bound(1, "e"))
            .WithLatestHit(0, [], [Node("a", wide), Node("b", "1"), Node("c", "2")])
            .WithLatestHit(1, [], [Node("d", "3"), Node("e", "4")])
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null);

        // a is cut at 24 characters + `…` (width 1+1+25+2 = 29), and with d (1+1+1+2 = 5) it is 34. The rest fill from the left: b → 39, c → 44, e → 49, so all fit in the budget of 60.
        var first = line.InlineValues[0];
        var second = line.InlineValues[1];
        Assert.Equal(new string('x', 24) + "…", first.Values[0].Summary);
        Assert.Equal("a=" + wide + " b=1 c=2", first.FullText);
        Assert.False(first.IsTruncated);
        Assert.Equal(["d=3", "e=4"], Values(line, statementId: 1));
        Assert.False(second.IsTruncated);
    }

    /// <summary>When the budget is exceeded, the values stop there, and the `…` at the end of the group says so (no count is shown). At least 1 value is shown regardless of the budget.</summary>
    [Fact]
    public void BuildLine_ShouldMarkTruncatedGroups_WhenBudgetIsExceeded()
    {
        var wide = new string('x', 30);
        var run = Line1WithTwoStatements()
            .WithBinding(ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(0, "a"), UiProjectStateBuilder.Bound(0, "b"), UiProjectStateBuilder.Bound(0, "c"),
                UiProjectStateBuilder.Bound(1, "d"), UiProjectStateBuilder.Bound(1, "e"))
            .WithLatestHit(0, [], [Node("a", wide), Node("b", wide), Node("c", wide)])
            .WithLatestHit(1, [], [Node("d", wide), Node("e", wide)])
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, 1, selectedStatementId: null);

        // Width of 1 value = 1 + 1 + 25 + 2 = 29. At least 1 value each makes 58, and a 2nd value (29) exceeds the budget of 60.
        Assert.Equal([1, 1], line.InlineValues.Select(group => group.Values.Count));
        Assert.Equal([true, true], line.InlineValues.Select(group => group.IsTruncated));
    }

    /// <summary>
    /// The line part exposes the group per statement, the `…` of a cut, and the origin and the tick of the values as data-*; the full text and the tick are in the hover text the pane passes.
    /// There is one expression mark at the head of a group of expression values (before the first expression). A group without expressions has only `no watch` (data-no-watch), without the mark.
    /// </summary>
    [Fact]
    public void CodeLineView_ShouldRenderInlineValueGroups()
    {
        using var context = new BunitContext();
        var at = DateTimeOffset.Parse("2026-09-28T12:00:00+00:00");
        var line = new CodeLine(
            1,
            [new CodeSegment([new CodeToken("a(); b();")], [], 0, false)],
            0,
            InlineValues:
            [
                new InlineValueGroup(0, [new InlineValue("n.Length", "3", "n.Length", "3"), new InlineValue("n", "abc", "n", "abc")], IsTruncated: true, FullText: "n.Length=3 n=abc p=1 q=2", TickSeq: 40, HitAt: at),
                new InlineValueGroup(1, [], IsTruncated: false, FullText: string.Empty, TickSeq: 95, HitAt: at),
            ]);

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, line)
            .Add(p => p.InlineTitle, group => $"{group.FullText} @{group.TickSeq}")
            .Add(p => p.NoWatchText, "no watch"));

        var groups = cut.FindAll("[data-inline-stmt-id]");
        Assert.Equal(["0", "1"], groups.Select(group => group.GetAttribute("data-inline-stmt-id")));
        Assert.Equal(["true", null], groups.Select(group => group.GetAttribute("data-inline-truncated")));
        Assert.Equal(["40", "95"], groups.Select(group => group.GetAttribute("data-inline-tick")));
        Assert.Equal("n.Length=3 n=abc p=1 q=2 @40", groups[0].GetAttribute("title"));
        Assert.Equal(["watch-expression", "watch-expression"], cut.FindAll(".inline-value").Select(value => value.GetAttribute("data-origin")));
        Assert.Equal("…", groups[0].QuerySelector(".inline-more")!.TextContent);
        Assert.Null(groups[1].QuerySelector(".inline-more"));
        Assert.Single(cut.FindAll(".inline-sep"));

        // The expression mark is only at the head of group 0 (before the first value). Group 1 has only `no watch`.
        var mark = Assert.Single(cut.FindAll("[data-mark]"));
        Assert.Equal("expression", mark.GetAttribute("data-mark"));
        Assert.Equal("0", mark.ParentElement!.GetAttribute("data-inline-stmt-id"));
        Assert.Null(mark.PreviousElementSibling);
        var noWatch = Assert.Single(cut.FindAll("[data-no-watch]"));
        Assert.Equal(("1", "no watch"), (noWatch.ParentElement!.GetAttribute("data-inline-stmt-id"), noWatch.TextContent));
        Assert.Null(groups[0].QuerySelector("[data-no-watch]"));
    }

    /// <summary>Inline values hold the tick and time they were recorded at (so that old values can be recognized as such on hover).</summary>
    [Fact]
    public void BuildLine_ShouldCarryTheTickOfTheLatestValue()
    {
        var run = Line1WithTwoStatements()
            .WithLatestValue(0, Node("n", "1"))
            .Build();
        var latest = Project(run).LatestRecordedValueOf(0)!;

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        var group = Assert.Single(line.InlineValues);
        Assert.Equal(latest.TickSeq, group.TickSeq);
        Assert.Equal(latest.Hit.At, group.HitAt);
    }

    /// <summary>
    /// Even when the latest value is "unknown" (a seek inside an interval whose value records were discarded), it is left empty, without a mark per line. The same for the selected statement
    /// (one notice bar in Code states the interval).
    /// </summary>
    [Fact]
    public void BuildLine_ShouldLeaveUnknownLatestValueEmpty_EvenForTheSelectedStatement()
    {
        var run = Line1WithTwoStatements().Build();
        Project(run).ApplySnapshot(UiProjectStateBuilder.DroppedTraceSnapshot());

        var selected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        Assert.Equal(LatestTraceStatus.Unknown, Project(run).LatestValueStatusOf(0));
        Assert.Empty(selected.InlineValues);
    }

    /// <summary>
    /// The values beside the line are shown only when the value of the last run is recorded. A statement that ran without recording after a value was recorded (after the Tracepoint was removed) is left empty,
    /// and the values of the neighboring statement do not change (the same answer as Values. Never substituted with an earlier value).
    /// </summary>
    [Fact]
    public void BuildLine_ShouldLeaveTheInlineValueEmpty_WhenTheStatementRanLaterWithoutRecording()
    {
        var run = Line1WithTwoStatements()
            .WithLatestValue(0, tickSeq: 50, threadId: 1, Node("n", "1"))
            .WithLatestValue(1, tickSeq: 80, threadId: 1, Node("m", "2"))
            .WithStatementHitAt(0, 80)
            .WithStatementHitAt(1, 80)
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: 0);

        Assert.Equal(LatestTraceStatus.NotRecorded, Project(run).LatestValueStatusOf(0));
        Assert.Equal(1, Assert.Single(line.InlineValues).StatementId);
    }

    private static UiProjectStateBuilder Line1WithTwoStatements() =>
        new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 5)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 6, endColumn: 10)
            .AtTick(100);

    private static IEnumerable<string> Values(CodeLine line, int statementId) =>
        line.InlineValues.Single(group => group.StatementId == statementId).Values.Select(value => value.Name + "=" + value.Summary);

    private static RunProjectState Project(RunState run) => run.Projects.Single();

    private static VariableNode Node(string name, string summary) => new(name, "T", summary, VariableKind.Primitive, []);
}

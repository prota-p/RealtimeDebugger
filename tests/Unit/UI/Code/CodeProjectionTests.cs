using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>Verifies the rules that split statement spans into line segments and put the intensity and selection on them.</summary>
public sealed class CodeProjectionTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["line1", "line2", "line3", "line4"];

    [Fact]
    public void Build_ShouldPaintEveryLineOfSpan()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 3)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, SourceLines);

        Assert.Equal([0, 10, 10, 0], lines.Select(line => line.Intensity));
        Assert.Equal(SourceLines, lines.Select(line => line.Text));
    }

    /// <summary>
    /// The span of a statement that has inner statements (such as `if`) stops at the header (does not include the inner statements), so
    /// when the body was not hit, the body lines are not painted with the outer heat.
    /// </summary>
    /// <remarks>
    /// If the span were extended to the body, the innermost statement covering the indentation of the body lines would be the outer `if`,
    /// and a band that reads as "the body is being executed" would appear. This is solved on the span side; the projection is not changed.
    /// </remarks>
    [Fact]
    public void Build_ShouldNotPaintBodyLines_WhenOuterSpanStopsAtHeader()
    {
        IReadOnlyList<string> source = ["if (flag)", "{", "    n = 1;", "}"];

        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            // Only the header of the if ("if (flag)" = columns 1..9. 10 with an exclusive end)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 10)
            // The statement of the body
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3, startColumn: 5, endColumn: 11)
            .AtTick(100)
            // The if was reached, but the body was not hit
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, source);

        Assert.Equal([10, 0, 0, 0], lines.Select(line => line.Intensity));
    }

    /// <summary>When the body was hit, only the statement of the body is painted (the indentation belongs to no statement).</summary>
    [Fact]
    public void BuildLine_ShouldPaintOnlyBodyStatement_WhenBodyIsHit()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 10)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3, startColumn: 5, endColumn: 11)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 100)
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, fileIndex: 0, ["if (flag)", "{", "    n = 1;", "}"], lineNumber: 3, selectedStatementId: null);

        Assert.Equal(["    ", "n = 1;"], line.Segments.Select(segment => segment.Text));
        Assert.Equal([null, 1], line.Segments.Select(segment => segment.StatementId));
        Assert.Equal([0, 10], line.Segments.Select(segment => segment.Intensity));
    }

    /// <summary>When one line has several statements, it is split by columns and each has its own intensity (statement resolution).</summary>
    [Fact]
    public void BuildLine_ShouldSplitLineIntoSegments_ByStatementColumns()
    {
        // "    n++; Log(n);" → s0 = cols 5..8 ("n++;"), s1 = cols 10..16 ("Log(n);")
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 5, endColumn: 9)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 10, endColumn: 17)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 99)
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, fileIndex: 0, ["    n++; Log(n);"], lineNumber: 1, selectedStatementId: null);

        Assert.Equal(["    ", "n++;", " ", "Log(n);"], line.Segments.Select(segment => segment.Text));
        Assert.Equal([null, 0, null, 1], line.Segments.Select(segment => segment.StatementId));
        Assert.Equal([0, 10, 0, 9], line.Segments.Select(segment => segment.Intensity));
        Assert.Equal(10, line.Intensity);
    }

    /// <summary>In nesting (such as a lambda body), the innermost wins, and the outer ones remain as a chain (to toggle outward by clicks).</summary>
    [Fact]
    public void BuildLine_ShouldPreferInnermostStatement_AndKeepOuterInChain()
    {
        // s0 = the whole line "Run(() => Step());" cols 1..19, s1 = the inner "Step()" cols 11..17
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 19)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 11, endColumn: 17)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 95)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 100)
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, fileIndex: 0, ["Run(() => Step());"], lineNumber: 1, selectedStatementId: null);

        Assert.Equal(["Run(() => ", "Step()", ");"], line.Segments.Select(segment => segment.Text));
        Assert.Equal([0, 1, 0], line.Segments.Select(segment => segment.StatementId));
        Assert.Equal([1, 0], line.Segments[1].StatementChain);
        Assert.Equal([5, 10, 5], line.Segments.Select(segment => segment.Intensity));
    }

    /// <summary>On the middle lines of a multi-line statement, the statement is from after the indentation to the end of the line; on the last line, up to the column of the closing brace. It does not own the indentation.</summary>
    [Fact]
    public void BuildLine_ShouldCoverMiddleLinesAfterIndent_OfMultiLineStatement()
    {
        var source = new[] { "while (x)", "{", "    x--;", "}" };
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 4, startColumn: 1, endColumn: 2)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3, startColumn: 5, endColumn: 9)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 100)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, source);

        Assert.Equal([0], lines[1].Segments.Select(segment => segment.StatementId));
        Assert.Equal(["    ", "x--;"], lines[2].Segments.Select(segment => segment.Text));
        Assert.Equal([null, 1], lines[2].Segments.Select(segment => segment.StatementId));
        Assert.Equal([1, 0], lines[2].Segments[1].StatementChain);
        Assert.Equal(["}"], lines[3].Segments.Select(segment => segment.Text));
        Assert.Equal([0], lines[3].Segments.Select(segment => segment.StatementId));
    }

    /// <summary>
    /// A span that closes at the start of a line (end column 1) has no characters on that line.
    /// When the span of the primary ctor of a positional record was cut at the start of the next line, the indentation and `,` of that line lit up in the color of the primary ctor.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldGiveNoCharacters_ToSpanClosingAtLineStart()
    {
        IReadOnlyList<string> source = ["public record User(", "    Guid Id,"];
        var run = new UiProjectStateBuilder()
            .WithFile("User.cs")
            // Primary ctor (the span closes at the start of line 2)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 2, startColumn: 15, endColumn: 1)
            // get_Id ("Guid Id")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 12)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .Build();

        var line = CodeProjection.BuildLine(Project(run), run.TickSeq, fileIndex: 0, source, lineNumber: 2, selectedStatementId: null);

        Assert.Equal(["    ", "Guid Id", ","], line.Segments.Select(segment => segment.Text));
        Assert.Equal([null, 1, null], line.Segments.Select(segment => segment.StatementId));
        Assert.Equal(0, line.Intensity);
    }

    /// <summary>
    /// Statements with the same start position (the primary ctor and the copy ctor on a record's name) are candidates for the same place, painted if any of them ran.
    /// In nesting (a getter inside the primary ctor) the inner one wins, and no statement owns the indentation from line 2 on.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldPaintPlace_WhenAnyStatementStartingThereRan()
    {
        IReadOnlyList<string> source = ["public record User(", "    Guid Id,", "    string Name);"];
        var run = new UiProjectStateBuilder()
            .WithFile("User.cs")
            // Primary ctor (from "User(" to the ")" of ");")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 3, startColumn: 15, endColumn: 17)
            // Copy ctor ("User")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 15, endColumn: 19)
            // get_Id, get_Name
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 12)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3, startColumn: 5, endColumn: 16)
            .AtTick(100)
            // The primary ctor and get_Name ran. The copy ctor and get_Id did not run
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 3, lastHitSeq: 100)
            .WithHeld(statementId: 0, 7)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, source);

        Assert.Equal(["public record ", "User", "("], lines[0].Segments.Select(segment => segment.Text));
        Assert.Equal([1, 0], lines[0].Segments[1].StatementChain);
        Assert.Equal([0, 10, 10], lines[0].Segments.Select(segment => segment.Intensity));
        Assert.NotNull(lines[0].Segments[1].Held);
        Assert.Equal(["    ", "Guid Id", ","], lines[1].Segments.Select(segment => segment.Text));
        Assert.Equal([0, 0, 10], lines[1].Segments.Select(segment => segment.Intensity));
        Assert.Null(lines[1].Segments[0].StatementId);
        Assert.Equal(["    ", "string Name", ")", ";"], lines[2].Segments.Select(segment => segment.Text));
        Assert.Equal([0, 10, 10, 0], lines[2].Segments.Select(segment => segment.Intensity));
    }

    /// <summary>When the outer statement is selected, the inner segments under it are selected too (selection range = the whole span of the statement).</summary>
    [Fact]
    public void BuildLine_ShouldMarkSelection_ForInnerAndOuterStatements()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 19)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 11, endColumn: 17)
            .Build();

        var innerSelected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, ["Run(() => Step());"], 1, selectedStatementId: 1);
        Assert.Equal([false, true, false], innerSelected.Segments.Select(segment => segment.IsSelected));

        var outerSelected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, ["Run(() => Step());"], 1, selectedStatementId: 0);
        Assert.Equal([true, true, true], outerSelected.Segments.Select(segment => segment.IsSelected));
    }

    [Fact]
    public void Build_ShouldIgnoreStatementsOfOtherFiles()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithFile("Other.cs")
            .WithStatement(fileIndex: 1, startLine: 1, endLine: 1)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, SourceLines);

        Assert.All(lines, line => Assert.Equal(0, line.Intensity));
        Assert.All(lines, line => Assert.Null(Assert.Single(line.Segments).StatementId));
    }

    /// <summary>
    /// Last hit 0 is the sentinel for "not executed". If it were interpreted as an age while the tick is young (less than 10),
    /// a statement that never ran would look hot.
    /// </summary>
    [Fact]
    public void Build_ShouldKeepUnexecutedStatementCold_WhileTickIsYoung()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .AtTick(3)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, SourceLines);

        Assert.Equal(0, lines[0].Intensity);
    }

    [Fact]
    public void Build_ShouldReturnEmpty_WhenSourceIsNotAvailable()
    {
        var run = new UiProjectStateBuilder().WithFile("Program.cs").Build();

        Assert.Empty(CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, []));
    }

    /// <summary>Line records are equal by content (the premise that lets a part's ShouldRender judge "do not render if the value is the same").</summary>
    [Fact]
    public void CodeLine_ShouldEqualByValue_AcrossSeparateProjections()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 5, endColumn: 9)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .Build();

        var first = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, ["    n++;"], 1, null);
        var second = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, ["    n++;"], 1, null);
        var selected = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, ["    n++;"], 1, selectedStatementId: 0);

        Assert.Equal(first, second);
        Assert.NotEqual(first, selected);
    }

    /// <summary>held is a mark independent of the Age (intensity). Even a completely cold statement is held if a thread is held there, and the line has the mark too.</summary>
    [Fact]
    public void BuildLine_ShouldMarkHeldSegment_IndependentlyOfIntensity()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3)
            .AtTick(100)
            .WithHeld(statementId: 0, 7, 9)
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, SourceLines);

        Assert.Equal([false, true, false, false], lines.Select(line => line.IsHeld));
        var held = Assert.Single(lines[1].Segments).Held;
        Assert.Equal(new HeldMarker(new HeldCount(2, 0), DateTimeOffset.UnixEpoch, LimitMs: null), held);
        Assert.Equal(0, lines[1].Intensity);
        Assert.Null(Assert.Single(lines[2].Segments).Held);
    }
    /// <summary>waited (the wait of a finite WaitPoint) is "last waited", so it does not disappear, but the mark decays by the same formula as the heat and is not shown once it leaves the window.</summary>
    [Fact]
    public void BuildLine_ShouldMarkWaitedSegment_AndFadeItOutOfTheWindow()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3)
            .AtTick(100)
            .WithWaited(statementId: 0, tickSeq: 98, waitMs: 300)
            .Build();
        var project = Project(run);

        // A difference of 2 from the tick being drawn → intensity 8 (the same levels as HeatIntensity).
        var fresh = CodeProjectionLines.All(project, currentTickSeq: 100, fileIndex: 0, SourceLines);
        Assert.Equal([false, true, false, false], fresh.Select(line => line.IsWaited));
        Assert.Equal(new WaitedMarker(300, DateTimeOffset.UnixEpoch, Intensity: 8), Assert.Single(fresh[1].Segments).Waited);
        Assert.Equal(0, fresh[1].Intensity);
        Assert.Null(Assert.Single(fresh[2].Segments).Waited);

        // Once it leaves the window (10 ticks), the mark itself is not shown (unlike held, it stays in the dictionary).
        var faint = CodeProjectionLines.All(project, currentTickSeq: 107, fileIndex: 0, SourceLines);
        Assert.Equal(1, Assert.Single(faint[1].Segments).Waited!.Intensity);

        var gone = CodeProjectionLines.All(project, currentTickSeq: 108, fileIndex: 0, SourceLines);
        Assert.All(gone, line => Assert.False(line.IsWaited));
        Assert.Null(Assert.Single(gone[1].Segments).Waited);
        Assert.True(project.Waited.ContainsKey(0));
    }

    /// <summary>Whether there is held is part of the value of the line (even the same line is re-rendered if held changes).</summary>
    [Fact]
    public void CodeLine_ShouldNotEqual_WhenHeldDiffers()
    {
        var cold = new UiProjectStateBuilder().WithFile("Program.cs").WithStatement(fileIndex: 0, startLine: 2, endLine: 2).AtTick(100).Build();
        var held = new UiProjectStateBuilder().WithFile("Program.cs").WithStatement(fileIndex: 0, startLine: 2, endLine: 2).AtTick(100).WithHeld(0).Build();

        var coldLine = CodeProjection.BuildLine(Project(cold), 100, fileIndex: 0, SourceLines, lineNumber: 2, selectedStatementId: null);
        var heldLine = CodeProjection.BuildLine(Project(held), 100, fileIndex: 0, SourceLines, lineNumber: 2, selectedStatementId: null);

        Assert.NotEqual(coldLine, heldLine);
    }

    /// <summary>
    /// The gutter aggregates the settings on statements starting on the line into one glyph per kind (T / W). The state is the worst one.
    /// An entry pointing to a statement not in the Map (Unbound) is not tied to a line, so it does not appear in the gutter. Watch Expression is not covered by the gutter.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldAggregateBindingsIntoGutterGlyphs()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 1, endColumn: 3)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 3, endColumn: 6)
            .WithStatement(fileIndex: 0, startLine: 3, endLine: 3)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(0), UiProjectStateBuilder.Invalid(1), UiProjectStateBuilder.Unbound(42))
            .WithBinding(ObservationConfigurationKind.WaitPoint, UiProjectStateBuilder.Bound(2))
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(0, "payload"))
            .Build();

        var lines = CodeProjectionLines.All(Project(run), run.TickSeq, fileIndex: 0, SourceLines);

        Assert.Empty(lines[0].Gutter);
        var tracepoint = Assert.Single(lines[1].Gutter);
        Assert.Equal("T", tracepoint.Glyph);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, tracepoint.State);
        // One item per entry in the report for the statements starting on the line.
        Assert.Equal([ObservationConfigurationEntryBindingStatus.Bound, ObservationConfigurationEntryBindingStatus.Invalid], tracepoint.Entries.Select(entry => entry.Status));
        var waitPoint = Assert.Single(lines[2].Gutter);
        Assert.Equal(("W", ObservationConfigurationEntryBindingStatus.Bound), (waitPoint.Glyph, waitPoint.State));
    }

    /// <summary>The gutter is part of the value of the line (re-rendered if the binding changes).</summary>
    [Fact]
    public void CodeLine_ShouldNotEqual_WhenGutterDiffers()
    {
        var plain = new UiProjectStateBuilder().WithFile("Program.cs").WithStatement(fileIndex: 0, startLine: 2, endLine: 2).Build();
        var bound = new UiProjectStateBuilder().WithFile("Program.cs").WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(0)).Build();

        Assert.NotEqual(
            CodeProjection.BuildLine(Project(plain), 100, 0, SourceLines, 2, null),
            CodeProjection.BuildLine(Project(bound), 100, 0, SourceLines, 2, null));
    }

    /// <summary>The range of the focused method is from the first line to the last line of the statements under that method.</summary>
    [Fact]
    public void FocusedMethodLines_ShouldSpanStatementsOfMethod()
    {
        var project = TwoMethodProject();

        var range = CodeProjection.FocusedMethodLines(project, fileIndex: 0, methodIndex: 1, statementId: null);

        Assert.Equal(new MethodLineRange(5, 8), range);
    }

    /// <summary>
    /// When a statement is selected, the range is resolved from the method the statement belongs to (`JumpToStatement`
    /// drops the method, so the reverse lookup is the projection's job).
    /// </summary>
    [Fact]
    public void FocusedMethodLines_ShouldResolveFromStatement_WhenMethodIsNotSelected()
    {
        var project = TwoMethodProject();

        var range = CodeProjection.FocusedMethodLines(project, fileIndex: 0, methodIndex: null, statementId: 2);

        Assert.Equal(new MethodLineRange(5, 8), range);
    }

    /// <summary>When a statement in another file is selected, it is not material for the band of this file.</summary>
    [Fact]
    public void FocusedMethodLines_ShouldBeNull_WhenStatementBelongsToAnotherFile()
    {
        var map = InstrumentationMapFactory.Map(
            files:
            [
                InstrumentationMapFactory.File("A.cs", [InstrumentationMapFactory.Method("M0")]),
                InstrumentationMapFactory.File("B.cs", [InstrumentationMapFactory.Method("M1", statementId: 1)]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1),
                InstrumentationMapFactory.Statement(fileId: 1, methodId: 0, startLine: 2),
            ]);
        var project = new RunProjectState(Guid.NewGuid(), "App", map, ProjectSourceSnapshot.Unknown);

        Assert.Null(CodeProjection.FocusedMethodLines(project, fileIndex: 0, methodIndex: null, statementId: 1));
    }

    /// <summary>Without a Focus there is no range (the band is not shown).</summary>
    [Fact]
    public void FocusedMethodLines_ShouldBeNull_WhenNothingIsFocused()
    {
        Assert.Null(CodeProjection.FocusedMethodLines(TwoMethodProject(), fileIndex: 0, methodIndex: null, statementId: null));
    }

    /// <summary>The first line is Start, lines within the range are Body, and lines outside are None. Lines without statements are also included in the range (because they are inside the method).</summary>
    [Fact]
    public void BuildLine_ShouldMarkLinesOfFocusedMethod()
    {
        var project = TwoMethodProject();
        IReadOnlyList<string> source = ["l1", "l2", "l3", "l4", "l5", "l6", "l7", "l8", "l9"];
        var range = CodeProjection.FocusedMethodLines(project, fileIndex: 0, methodIndex: 1, statementId: null);

        var lines = CodeProjectionLines.All(project, currentTickSeq: 100, fileIndex: 0, source, focusedMethod: range);

        Assert.Equal(
            [
                CodeMethodMark.None, CodeMethodMark.None, CodeMethodMark.None, CodeMethodMark.None,
                CodeMethodMark.Start, CodeMethodMark.Body, CodeMethodMark.Body, CodeMethodMark.Body,
                CodeMethodMark.None,
            ],
            lines.Select(line => line.MethodMark));
    }

    /// <summary>The band is part of the value of the line (re-rendered if the Focus moves).</summary>
    [Fact]
    public void CodeLine_ShouldNotEqual_WhenMethodMarkDiffers()
    {
        var project = TwoMethodProject();
        IReadOnlyList<string> source = ["l1", "l2", "l3", "l4", "l5", "l6", "l7", "l8", "l9"];

        Assert.NotEqual(
            CodeProjection.BuildLine(project, 100, 0, source, 5, null),
            CodeProjection.BuildLine(project, 100, 0, source, 5, null, focusedMethod: new MethodLineRange(5, 8)));
    }

    /// <summary>M0 is lines 1 to 2, and M1 is lines 5 to 8 (with statements on lines 5 and 8).</summary>
    private static RunProjectState TwoMethodProject()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0"), InstrumentationMapFactory.Method("M1", statementId: 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1, endLine: 2),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 5, endLine: 5),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 8, endLine: 8),
            ]);

        return new RunProjectState(Guid.NewGuid(), "App", map, ProjectSourceSnapshot.Unknown);
    }

    private static RunProjectState Project(RunState run) => run.Projects.Single();
}

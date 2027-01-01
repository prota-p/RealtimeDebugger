using Bunit;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>Verifies the DOM drawn by one line of Code (the part alone, no DI).</summary>
public sealed class CodeLineViewTests
{
    [Fact]
    public void CodeLineView_ShouldExposeLineAndSegments_AsDataAttributes()
    {
        using var context = new BunitContext();

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, Line(17, 9, Plain("    "), Statement("n++;", chain: [4], intensity: 9, selected: true), Statement("Log(n);", chain: [5], intensity: 3))));

        var line = cut.Find("[data-line]");
        Assert.Equal("17", line.GetAttribute("data-line"));
        Assert.Equal("9", line.GetAttribute("data-intensity"));

        var segments = cut.FindAll("[data-stmt-id]");
        Assert.Equal(["4", "5"], segments.Select(segment => segment.GetAttribute("data-stmt-id")));
        Assert.Equal(["9", "3"], segments.Select(segment => segment.GetAttribute("data-intensity")));
        Assert.Equal(["true", "false"], segments.Select(segment => segment.GetAttribute("data-selected")));
        Assert.Equal("    n++;Log(n);", cut.Find(".code-line-text").TextContent);
    }

    /// <summary>held is exposed by data-held, the color kind (data-held-kind), and title (the text the pane passes). Lines and segments that are not held have no such attributes.</summary>
    [Fact]
    public void CodeLineView_ShouldExposeHeld_AsDataAttributeAndTitle()
    {
        using var context = new BunitContext();
        var heldSegment = Statement("Wait();", chain: [4], intensity: 0) with { Held = new HeldMarker(new HeldCount(2, 0), DateTimeOffset.UnixEpoch, LimitMs: null) };

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, new CodeLine(3, [heldSegment, Statement("Next();", chain: [5], intensity: 0)], 0, HeldKind: HeldKind.Infinite))
            .Add(p => p.HeldTitle, held => $"held by {held.Threads.Infinite}"));

        Assert.Equal(("true", "infinite"), (cut.Find("[data-line]").GetAttribute("data-held"), cut.Find("[data-line]").GetAttribute("data-held-kind")));
        Assert.Equal(("true", "infinite"), (cut.Find("[data-stmt-id='4']").GetAttribute("data-held"), cut.Find("[data-stmt-id='4']").GetAttribute("data-held-kind")));
        Assert.Equal("held by 2", cut.Find("[data-stmt-id='4']").GetAttribute("title"));
        Assert.Null(cut.Find("[data-stmt-id='5']").GetAttribute("data-held"));
        Assert.Null(cut.Find("[data-stmt-id='5']").GetAttribute("data-held-kind"));
    }

    /// <summary>The held mark of a line comes right after the code text and before the values at the right of the line. Infinite and finite are not mixed; if both exist, 2 marks are lined up (infinite first). The breakdown is on hover.</summary>
    [Fact]
    public void CodeLineView_ShouldPlaceHeldMarksAfterTheCode_InfiniteFirst()
    {
        using var context = new BunitContext();
        var held = new HeldMarker(new HeldCount(2, 1), DateTimeOffset.UnixEpoch, LimitMs: 500);
        var line = new CodeLine(3, [Statement("Wait();", chain: [4], intensity: 0) with { Held = held }], 0, HeldKind: HeldKind.Infinite, InlineValues:
        [
            new InlineValueGroup(4, [new InlineValue("x", "1", "x", "1")], IsTruncated: false, FullText: "x=1", TickSeq: 1, HitAt: DateTimeOffset.UnixEpoch),
        ])
        {
            StartingHeld = held,
        };

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, line)
            .Add(p => p.HeldTitle, marker => $"{marker.Threads.Infinite}+{marker.Threads.Finite}"));

        var marks = cut.FindAll("[data-held-mark]");
        Assert.Equal([("infinite", "2"), ("finite", "1")], marks.Select(mark => (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads"))));
        Assert.Equal("2+1", marks[0].ParentElement!.GetAttribute("title"));
        var children = cut.Find("[data-line]").Children.ToList();
        var text = children.FindIndex(child => child.QuerySelector("[data-stmt-id]") is not null);
        var mark = children.FindIndex(child => child.QuerySelector("[data-held-mark]") is not null);
        var values = children.FindIndex(child => child.QuerySelector("[data-inline-stmt-id]") is not null);
        Assert.Equal((text + 1, text + 2), (mark, values));
    }

    /// <summary>
    /// The held mark is shown also on a line whose held statement is selected. The mark is an element separate from the statement segment that has the selection outline, so the outline does not hide it
    /// (with only an underline on the segment, it was hidden under the outline when selected).
    /// </summary>
    [Fact]
    public void CodeLineView_ShouldShowHeldMarkApartFromTheSegment_WhenTheHeldStatementIsSelected()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .AtTick(100)
            .WithHeld(statementId: 0, 7, 8, 9)
            .Build();
        var line = CodeProjection.BuildLine(run.Projects.Single(), run.TickSeq, 0, ["line1", "    Wait();"], 2, selectedStatementId: 0);
        using var context = new BunitContext();

        var cut = context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, line));

        Assert.Equal("true", cut.Find("[data-stmt-id='0']").GetAttribute("data-selected"));
        var mark = Assert.Single(cut.FindAll("[data-line] [data-held-mark]"));
        Assert.Null(mark.Closest("[data-stmt-id]"));
        Assert.Equal(("infinite", "3"), (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads")));
    }

    /// <summary>waited is a separate attribute from held (with the length and intensity). If the same segment has both, the hover has 2 lines.</summary>
    [Fact]
    public void CodeLineView_ShouldExposeWaited_WithMillisecondsAndIntensity()
    {
        using var context = new BunitContext();
        var waitedSegment = Statement("Slow();", chain: [4], intensity: 0) with
        {
            Held = new HeldMarker(new HeldCount(1, 0), DateTimeOffset.UnixEpoch, LimitMs: null),
            Waited = new WaitedMarker(300, DateTimeOffset.UnixEpoch, Intensity: 7),
        };

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, new CodeLine(3, [waitedSegment, Statement("Next();", chain: [5], intensity: 0)], 0, HeldKind: HeldKind.Infinite, IsWaited: true))
            .Add(p => p.HeldTitle, held => $"held by {held.Threads.Infinite}")
            .Add(p => p.WaitedTitle, waited => $"waited {waited.WaitMs}"));

        Assert.Equal("true", cut.Find("[data-line]").GetAttribute("data-waited"));
        var segment = cut.Find("[data-stmt-id='4']");
        Assert.Equal("true", segment.GetAttribute("data-waited"));
        Assert.Equal("300", segment.GetAttribute("data-waited-ms"));
        Assert.Equal("7", segment.GetAttribute("data-waited-intensity"));
        Assert.Equal("held by 1\nwaited 300", segment.GetAttribute("title"));
        Assert.Null(cut.Find("[data-stmt-id='5']").GetAttribute("data-waited"));
    }

    /// <summary>The gutter is exposed by data-gutter (the code of the kind) and data-binding (the state), and receives its hover text from the pane. A mark is a shape, not a letter (shape = kind, fill = state).</summary>
    [Fact]
    public void CodeLineView_ShouldExposeGutterMarks_AsDataAttributes()
    {
        using var context = new BunitContext();
        var line = new CodeLine(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true, Gutter:
        [
            new CodeGutterMark("T", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)]),
            new CodeGutterMark("W", ObservationConfigurationEntryBindingStatus.Invalid, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Invalid, "duplicate")]),
        ]);

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, line)
            .Add(p => p.GutterTitle, mark => $"{mark.Glyph}:{mark.Entries.Count}"));

        var marks = cut.FindAll("[data-gutter]");
        Assert.Equal(["T", "W"], marks.Select(mark => mark.GetAttribute("data-gutter")));
        Assert.Equal(["bound", "invalid"], marks.Select(mark => mark.GetAttribute("data-binding")));
        Assert.Equal("W:1", marks[1].GetAttribute("title"));
        Assert.Equal(
            [("trace", "on"), ("waitFinite", "problem")],
            marks.Select(mark => (mark.QuerySelector("[data-mark]")!.GetAttribute("data-mark")!, mark.QuerySelector("[data-mark]")!.GetAttribute("data-mark-state")!)));
        Assert.All(marks, mark => Assert.Empty(mark.TextContent.Trim()));
    }

    /// <summary>The shape of the wait slot is chosen by the placed length: infinite = a round pause, finite = a round clock. The hint in a slot with nothing placed is the finite shape, which is what a click places.</summary>
    [Fact]
    public void CodeLineView_ShouldChooseTheWaitShape_ByTheLengthOfThePlacedWait()
    {
        using var context = new BunitContext();
        CodeLine LineWith(TimeSpan? wait) => new(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true, Gutter: wait is null
            ? null
            : [new CodeGutterMark("W", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)]) { Wait = wait }]);

        string? ShapeOf(TimeSpan? wait) =>
            context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, LineWith(wait))).Find("[data-gutter=W] [data-mark]").GetAttribute("data-mark");

        Assert.Equal(
            ["waitInfinite", "waitFinite", "waitFinite"],
            new TimeSpan?[] { Timeout.InfiniteTimeSpan, TimeSpan.FromMilliseconds(700), null }.Select(ShapeOf));
    }

    /// <summary>A value recording mark with rejected expressions has a problem even when the binding is bound (a `!` overlay). The count is data-rejected-expressions.</summary>
    [Fact]
    public void CodeLineView_ShouldMarkTheTraceAsProblem_WhenAnExpressionIsRejected()
    {
        using var context = new BunitContext();
        var rejected = new RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult(
            4, "order.Nope", RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus.ParseError, "unknown member");
        var line = new CodeLine(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true, Gutter:
        [
            new CodeGutterMark("T", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)]) { Rejected = [rejected] },
        ]);

        var cut = context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, line));

        var trace = cut.Find("[data-gutter=T]");
        Assert.Equal(("bound", "1"), (trace.GetAttribute("data-binding"), trace.GetAttribute("data-rejected-expressions")));
        Assert.Equal("problem", trace.QuerySelector("[data-mark]")!.GetAttribute("data-mark-state"));
        Assert.NotNull(trace.QuerySelector("[data-mark-overlay=problem]"));
        Assert.Null(cut.Find("[data-gutter=W]").GetAttribute("data-rejected-expressions"));
    }

    /// <summary>The tone of a mark is data-tone. An off mark (no State) has data-binding none, and a slot without a mark has no data-tone.</summary>
    [Fact]
    public void CodeLineView_ShouldExposeGutterTone_AsDataAttribute()
    {
        using var context = new BunitContext();
        var line = new CodeLine(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true, Gutter:
        [
            new CodeGutterMark("T", null, [], GutterTone.Off),
        ]);
        var own = line with
        {
            Gutter =
            [
                new CodeGutterMark("T", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)], GutterTone.Own),
                new CodeGutterMark("W", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)], GutterTone.Own),
            ],
        };

        var cut = context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, line));
        var slots = cut.FindAll("[data-gutter]");
        Assert.Equal(["off", null], slots.Select(slot => slot.GetAttribute("data-tone")));
        Assert.Equal(["none", "none"], slots.Select(slot => slot.GetAttribute("data-binding")));

        cut.Render(parameters => parameters.Add(p => p.Line, own));
        slots = cut.FindAll("[data-gutter]");
        Assert.Equal(["own", "own"], slots.Select(slot => slot.GetAttribute("data-tone")));
        Assert.Equal(["bound", "bound"], slots.Select(slot => slot.GetAttribute("data-binding")));
    }

    /// <summary>
    /// A line where a statement starts always has the T / W slots, and a slot without a mark is none. A click on a slot passes the number of the drawn line and the glyph to the parent
    /// (the parent does not hold the line number: parts are reused by position, and a click arriving after a reorder took effect on the neighboring line).
    /// </summary>
    [Fact]
    public void CodeLineView_ShouldRenderGutterSlots_AndRaiseDrawnLineAndGlyphOnClick()
    {
        using var context = new BunitContext();
        CodeLineView.GutterClick? clicked = null;
        var line = new CodeLine(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true, Gutter:
        [
            new CodeGutterMark("T", ObservationConfigurationEntryBindingStatus.Bound, [new GutterEntry(null, ObservationConfigurationEntryBindingStatus.Bound, null)]),
        ]);

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, line)
            .Add(p => p.OnGutterClick, click => clicked = click)
            .Add(p => p.GutterTitle, mark => "remove " + mark.Glyph)
            .Add(p => p.GutterAddTitle, glyph => "add " + glyph));

        var slots = cut.FindAll("[data-gutter]");
        Assert.Equal(["T", "W"], slots.Select(slot => slot.GetAttribute("data-gutter")));
        Assert.Equal(["bound", "none"], slots.Select(slot => slot.GetAttribute("data-binding")));
        Assert.Equal(["remove T", "add W"], slots.Select(slot => slot.GetAttribute("title")));

        cut.Find("[data-gutter='W']").Click();
        Assert.Equal(new CodeLineView.GutterClick(3, "W"), clicked);
    }

    /// <summary>A line where no statement starts (the continuation of a multi-line statement, an empty line) has no slots.</summary>
    [Fact]
    public void CodeLineView_ShouldRenderNoGutterSlots_WhereNoStatementStarts()
    {
        using var context = new BunitContext();

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, new CodeLine(4, [Statement("  .Then();", chain: [4], intensity: 0)], 0)));

        Assert.Empty(cut.FindAll("[data-gutter]"));
    }

    /// <summary>pending is local state of the pane. The slot exposes data-pending, and the line is re-rendered when it changes (even if Line has the same value).</summary>
    [Fact]
    public void CodeLineView_ShouldExposePending_AndRerenderWhenItChanges()
    {
        using var context = new BunitContext();
        var line = new CodeLine(3, [Statement("Step();", chain: [4], intensity: 0)], 0, HasStatementStart: true);

        var cut = context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, line));
        Assert.Null(cut.Find("[data-gutter='T']").GetAttribute("data-pending"));

        cut.Render(parameters => parameters.Add(p => p.Line, line).Add(p => p.PendingGlyphs, new[] { "T" }));
        Assert.Equal("true", cut.Find("[data-gutter='T']").GetAttribute("data-pending"));
        Assert.Null(cut.Find("[data-gutter='W']").GetAttribute("data-pending"));

        cut.Render(parameters => parameters.Add(p => p.Line, line).Add(p => p.PendingGlyphs, Array.Empty<string>()));
        Assert.Null(cut.Find("[data-gutter='T']").GetAttribute("data-pending"));
    }

    /// <summary>A click passes the statement chain (from innermost outward) to the parent as is. The part does not decide which one to select.</summary>
    [Fact]
    public void CodeLineView_ShouldRaiseStatementChain_WhenSegmentIsClicked()
    {
        using var context = new BunitContext();
        IReadOnlyList<int>? raised = null;

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, Line(1, 10, Statement("Step()", chain: [7, 3], intensity: 10)))
            .Add(p => p.OnSelectStatement, chain => raised = chain));

        cut.Find("[data-stmt-id='7']").Click();

        Assert.Equal([7, 3], raised);
    }

    /// <summary>
    /// The parent re-renders every tick, but no DOM diff is taken for a line whose value did not change.
    /// Blazor treats record-type parameters as "may have changed", so unless the part stops it, all visible lines are re-rendered every tick.
    /// </summary>
    [Fact]
    public void CodeLineView_ShouldNotRerender_WhenLineIsUnchangedByValue()
    {
        using var context = new BunitContext();
        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, Line(1, 5, Statement("x", chain: [0], intensity: 5))));

        cut.Render(parameters => parameters.Add(p => p.Line, Line(1, 5, Statement("x", chain: [0], intensity: 5))));

        Assert.Equal(1, cut.RenderCount);

        cut.Render(parameters => parameters.Add(p => p.Line, Line(1, 4, Statement("x", chain: [0], intensity: 4))));

        Assert.Equal(2, cut.RenderCount);
        Assert.Equal("4", cut.Find("[data-line]").GetAttribute("data-intensity"));
    }

    /// <summary>The range of the focused method is exposed by data-method-selected (the first line and the body are distinguished). Lines outside have no attribute.</summary>
    [Fact]
    public void CodeLineView_ShouldExposeFocusedMethod_AsDataAttribute()
    {
        using var context = new BunitContext();

        var cut = context.Render<CodeLineView>(parameters => parameters
            .Add(p => p.Line, Line(5, 0, Plain("void Run()")) with { MethodMark = CodeMethodMark.Start }));
        Assert.Equal("start", cut.Find("[data-line]").GetAttribute("data-method-selected"));

        cut.Render(parameters => parameters
            .Add(p => p.Line, Line(6, 0, Plain("    n++;")) with { MethodMark = CodeMethodMark.Body }));
        Assert.Equal("body", cut.Find("[data-line]").GetAttribute("data-method-selected"));

        cut.Render(parameters => parameters.Add(p => p.Line, Line(9, 0, Plain("}"))));
        Assert.Null(cut.Find("[data-line]").GetAttribute("data-method-selected"));
    }

    private static CodeLine Line(int number, int intensity, params CodeSegment[] segments) => new(number, segments, intensity);

    private static CodeSegment Plain(string text) => new([new CodeToken(text)], [], 0, false);

    private static CodeSegment Statement(string text, int[] chain, int intensity, bool selected = false) =>
        new([new CodeToken(text)], chain, intensity, selected);
}

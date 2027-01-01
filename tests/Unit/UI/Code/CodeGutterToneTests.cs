using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>
/// The tone of gutter marks (the table in ui/observation-settings.md「ガターのアイコン」): what is being sent (the binding of the rows of the current set) decides the mark, and the intent of the current set decides the off mark.
/// There are only 2 tones, own (being sent) and off (has value recording, but it is off). Only what was sent has a binding (sets that are not current and rows that are off do not appear in the report).
/// </summary>
public sealed class CodeGutterToneTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["line1"];

    private const string Probe = "probe";

    [Fact]
    public void Tones_ShouldBeOnlyOwnAndOff()
    {
        Assert.Equal([GutterTone.Own, GutterTone.Off], Enum.GetValues<GutterTone>());
    }

    [Fact]
    public void Tone_ShouldBeOwn_WhenTheCurrentSetSendsTheRow()
    {
        var mark = TraceMark(
            Default(Row(Key, 0)),
            UiProjectStateBuilder.Bound(0));

        Assert.Equal((GutterTone.Own, (ObservationConfigurationEntryBindingStatus?)ObservationConfigurationEntryBindingStatus.Bound), (mark!.Tone, mark.State));
        Assert.Equal([(string?)null], mark.Entries.Select(entry => entry.Expression));
    }

    [Fact]
    public void Tone_ShouldBeOff_WhenTheRowOfTheCurrentSetIsSwitchedOff()
    {
        var mark = TraceMark(Default(Row(Key, 0, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false } }));

        Assert.Equal((GutterTone.Off, (ObservationConfigurationEntryBindingStatus?)null), (mark!.Tone, mark.State));
        Assert.Empty(mark.Entries);
    }

    [Fact]
    public void Tone_ShouldHaveNoMark_WhenTheRowIsSentButItsBindingHasNotArrived()
    {
        // Never let a row that should be being sent read as "off" (until the judgment arrives, or when the focused run is another build).
        Assert.Null(TraceMark(Default(Row(Key, 0))));
        Assert.Null(WaitMark(Default(WaitRow(Key, 0, TimeSpan.FromMilliseconds(100)))));
    }

    [Fact]
    public void Tone_ShouldHaveNoMark_WhenTheCurrentSetHasNoRow()
    {
        Assert.Null(TraceMark(Default()));
    }

    /// <summary>Rows of a set that is not current are not sent (no binding), and intent is looked up only from the current set, so they do not appear in the gutter (no off mark either).</summary>
    [Fact]
    public void Tone_ShouldIgnoreRowsOfASetThatIsNotCurrent()
    {
        var line = BuildLine(
            [Default(), Set(Probe, Row(Key, 0, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false } }, WaitRow(Key, 0, Timeout.InfiniteTimeSpan))],
            tracepoints: [],
            waitPoints: []);

        Assert.Empty(line.Gutter);
    }

    /// <summary>When the current set changes, the off rows of that set become off marks (the gutter looks at the current set).</summary>
    [Fact]
    public void Tone_ShouldFollowTheCurrentSet()
    {
        var line = BuildLine(
            [Default(), Set(Probe, Row(Key, 0, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false } })],
            tracepoints: [],
            waitPoints: [],
            currentSetId: Probe);

        Assert.Equal(GutterTone.Off, Assert.Single(line.Gutter).Tone);
    }

    [Fact]
    public void WaitTone_ShouldBeOwn_WhenTheCurrentSetSendsTheWait()
    {
        var mark = WaitMark(
            Default(WaitRow(Key, 0, Timeout.InfiniteTimeSpan)),
            UiProjectStateBuilder.Bound(0));

        Assert.Equal(GutterTone.Own, mark!.Tone);
    }

    /// <summary>A wait mark holds the placed length (material for choosing the infinite / finite shape. The judgment does not carry the length, so it is looked up from the row of the current set).</summary>
    [Fact]
    public void WaitMark_ShouldCarryTheLengthOfTheRow()
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, WaitMark(Default(WaitRow(Key, 0, Timeout.InfiniteTimeSpan)), UiProjectStateBuilder.Bound(0))!.Wait);
        Assert.Equal(TimeSpan.FromMilliseconds(700), WaitMark(Default(WaitRow(Key, 0, TimeSpan.FromMilliseconds(700))), UiProjectStateBuilder.Bound(0))!.Wait);
    }

    /// <summary>A wait has no off (the waits of the current set are always sent). A row without a wait makes no W mark.</summary>
    [Fact]
    public void WaitTone_ShouldNeverBeOff()
    {
        Assert.Null(WaitMark(Default(WaitRow(Key, 0, Timeout.InfiniteTimeSpan) with { Trace = new TraceIntent(Enabled: false, []) })));
        Assert.Null(WaitMark(Default(Row(Key, 0) with { Trace = null, Note = "n" })));
    }

    /// <summary>
    /// Expressions whose compile the debuggee rejected are carried by the value recording mark even when the binding is bound (the same judgment as the slot of an Observation Set Row. The mark has a problem).
    /// They are not carried by the wait mark. Empty if there are only accepted expressions.
    /// </summary>
    [Fact]
    public void TraceMark_ShouldCarryTheRejectedExpressions_EvenWhenBound()
    {
        var rejected = new TraceValueExpressionCompilationResult(0, "order.Nope", TraceValueExpressionCompilationStatus.ParseError, "unknown member");
        var accepted = new TraceValueExpressionCompilationResult(0, "order.Total", TraceValueExpressionCompilationStatus.Accepted, string.Empty);
        var set = Default(Row(Key, 0, "order.Total", "order.Nope") with { Wait = Timeout.InfiniteTimeSpan });

        var line = BuildLine([set], [UiProjectStateBuilder.Bound(0)], [UiProjectStateBuilder.Bound(0)], feedback: [accepted, rejected]);

        var trace = line.Gutter.Single(mark => mark.Glyph == "T");
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, trace.State);
        Assert.Equal([rejected], trace.Rejected);
        Assert.Empty(line.Gutter.Single(mark => mark.Glyph == "W").Rejected);

        var fine = BuildLine([set], [UiProjectStateBuilder.Bound(0)], [], feedback: [accepted]);
        Assert.Empty(fine.Gutter.Single(mark => mark.Glyph == "T").Rejected);
    }

    private const string Key = InstrumentationMapFactory.DefaultProjectStableKey;

    private static CodeGutterMark? TraceMark(ObservationSet current, params BindingEntrySnapshot[] tracepoints) =>
        BuildLine([current], tracepoints, []).Gutter.SingleOrDefault(mark => mark.Glyph == "T");

    private static CodeGutterMark? WaitMark(ObservationSet current, params BindingEntrySnapshot[] waitPoints) =>
        BuildLine([current], [], waitPoints).Gutter.SingleOrDefault(mark => mark.Glyph == "W");

    private static CodeLine BuildLine(ObservationSet[] sets, BindingEntrySnapshot[] tracepoints, BindingEntrySnapshot[] waitPoints, string currentSetId = ObservationSet.DefaultId, TraceValueExpressionCompilationResult[]? feedback = null)
    {
        var builder = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1);
        if (feedback is not null)
        {
            builder.WithCompilationFeedback(feedback);
        }

        if (tracepoints.Length > 0)
        {
            builder.WithBinding(ObservationConfigurationKind.Tracepoint, tracepoints);
        }

        if (waitPoints.Length > 0)
        {
            builder.WithBinding(ObservationConfigurationKind.WaitPoint, waitPoints);
        }

        var run = builder.Build();
        var project = Assert.Single(run.Projects);
        var configuration = sets.Any(set => set.Id == Probe) ? AcceptedObservationConfiguration.FromSets(sets, currentSetId) : AcceptedObservationConfiguration.FromSets([Set(Probe), .. sets], currentSetId);
        var intent = GutterIntent.Of(configuration, project.InstrumentationMap.ProjectStableKey);
        return CodeProjection.BuildLine(project, run.TickSeq, fileIndex: 0, SourceLines, lineNumber: 1, selectedStatementId: null, intent: intent);
    }
}

using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using System.Text.Json;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>Pins the reading of the JSON form of a row and a `Screenshot` (the project and the statement are passed from the URL). Reading and writing a whole set belongs to <see cref="ObservationConfigurationFileSerializerTests"/>.</summary>
public sealed class ObservationConfigurationDocumentMapperTests
{
    private static readonly StatementAnchorDocument Anchor = new("Services\\Checkout.cs", "Shop.Checkout.Handle(Order)", "var total =\n    Sum(order);", 1);

    [Fact]
    public void TryToRow_ShouldTakeProjectAndStatementFromCaller_AndKeepExpressionOrder()
    {
        var document = new ObservationSetRowDocument(Trace: new TraceDocument(Enabled: false, Expressions: [new("b"), new("a")]), Note: "note", Anchor: Anchor);

        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, document, "loc", out var row, out var error), error);
        Assert.Equal(("src/Shop", 12, false, "note"), (row.ProjectStableKey, row.StatementId, row.Trace!.Enabled, row.Note));
        Assert.Equal(["b", "a"], row.Expressions);
        Assert.Null(row.Wait);
    }

    [Fact]
    public void TryToRow_ShouldEnableTheTraceByDefault_AndAllowAMissingAnchor()
    {
        // A request to place a row may omit the anchor (it is added from a connected build). If the on / off of the trace is omitted, it is on.
        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, new ObservationSetRowDocument(Trace: new TraceDocument()), "loc", out var row, out var error), error);
        Assert.Equal(TraceIntent.On.Enabled, row.Trace!.Enabled);
        Assert.Empty(row.Expressions);
        Assert.Null(row.Anchor);
    }

    /// <summary>A row that omits both `trace` and `wait` neither records values nor makes a thread wait (rejecting empty rows is the job of input validation).</summary>
    [Fact]
    public void TryToRow_ShouldReadAnOmittedTraceAndWait_AsAbsent()
    {
        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, new ObservationSetRowDocument(), "loc", out var row, out var error), error);
        Assert.Null(row.Trace);
        Assert.Null(row.Wait);
        Assert.True(row.IsEmpty);
    }

    [Fact]
    public void TryToRow_ShouldNormalizeTheAnchor()
    {
        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, new ObservationSetRowDocument(Anchor: Anchor), "loc", out var row, out var error), error);

        // The separator becomes `/`, and in the text consecutive spaces and line breaks become one space.
        Assert.Equal(new StatementAnchor("Services/Checkout.cs", "Shop.Checkout.Handle(Order)", "var total = Sum(order);", 1), row.Anchor);
    }

    [Fact]
    public void TryToRow_ShouldRejectMissingProjectOrStatement_WithLocation()
    {
        Assert.False(ObservationConfigurationDocumentMapper.TryToRow(null, 12, new ObservationSetRowDocument(), "sets['s'].rows[0]", out _, out var error));
        Assert.Equal("sets['s'].rows[0]: project and statementId are required", error);
        Assert.False(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", null, new ObservationSetRowDocument(), "loc", out _, out _));
    }

    [Fact]
    public void TryToRow_ShouldRejectAnIncompleteAnchor()
    {
        var document = new ObservationSetRowDocument(Anchor: Anchor with { Occurrence = null });

        Assert.False(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, document, "loc", out _, out var error));
        Assert.Equal("loc.anchor: file, method, text and occurrence are required", error);
    }

    [Theory]
    [InlineData("250", 250)]
    [InlineData("\"infinite\"", -1)]
    public void TryToRow_ShouldReadWaitMs(string waitMsJson, int expectedMilliseconds)
    {
        var document = new ObservationSetRowDocument(Wait: new WaitDocument(JsonSerializer.Deserialize<JsonElement>(waitMsJson)));

        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 3, document, "loc", out var row, out var error), error);
        Assert.Equal(expectedMilliseconds == -1 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(expectedMilliseconds), row.Wait);
    }

    /// <summary>If `wait` is written, its length is required (there is no wait without a length).</summary>
    [Fact]
    public void TryToRow_ShouldRejectAWait_WithoutALength()
    {
        Assert.False(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 3, new ObservationSetRowDocument(Wait: new WaitDocument()), "loc", out _, out var error));
        Assert.StartsWith("loc.wait.ms: must be an integer", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryToRow_ShouldRejectMalformedWaitMs()
    {
        var document = new ObservationSetRowDocument(Wait: new WaitDocument(JsonSerializer.Deserialize<JsonElement>("\"forever\"")));

        Assert.False(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 3, document, "loc", out _, out var error));
        Assert.StartsWith("loc.wait.ms: must be an integer", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ToDocument_ShouldWriteInfiniteWaitAsString_AndFiniteAsMilliseconds()
    {
        var infinite = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSetRow("src/Shop", 1, Trace: null, Timeout.InfiniteTimeSpan, null));
        var finite = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSetRow("src/Shop", 1, Trace: null, TimeSpan.FromMilliseconds(250), null));
        var none = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSetRow("src/Shop", 1, TraceIntent.On, Wait: null, null));

        Assert.Equal("infinite", infinite.Wait!.Ms!.Value.GetString());
        Assert.Equal(250, finite.Wait!.Ms!.Value.GetInt64());
        Assert.Null(none.Wait);
        Assert.Null(none.Trace!.Expressions);
    }

    /// <summary>What is absent (a trace, a wait) is omitted together with its field, and a trace that is switched off is written with its expressions.</summary>
    [Fact]
    public void ToDocument_ShouldOmitAnAbsentTrace_AndKeepTheExpressionsOfASwitchedOffTrace()
    {
        var waitOnly = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSetRow("src/Shop", 1, Trace: null, TimeSpan.FromMilliseconds(250), null));
        var off = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSetRow("src/Shop", 1, TraceIntent.Of("x") with { Enabled = false }, Wait: null, null));

        Assert.Null(waitOnly.Trace);
        Assert.False(off.Trace!.Enabled);
        Assert.Equal([new WatchExpressionDocument("x")], off.Trace.Expressions!);
    }

    /// <summary>The extent and the step limit are read per expression. A number equal to the default gives the same Watch Expression whether it is written or not.</summary>
    [Fact]
    public void TryToRow_ShouldReadExtentAndSteps_AndTreatTheDefaultsAsOmitted()
    {
        var document = new ObservationSetRowDocument(Trace: new TraceDocument(Expressions:
        [
            new("order.Lines", new TraceValueExtent(Depth: 1, Elements: 10), Steps: 500),
            new("order.Total", new TraceValueExtent(Depth: 0, Elements: 0, Chars: 256), Steps: 10_000),
            new("order.Note", new TraceValueExtent(Chars: 4_000)),
        ]));

        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, document, "loc", out var row, out var error), error);

        Assert.Equal(
            [new WatchExpression("order.Lines", Depth: 1, Elements: 10, Steps: 500), new WatchExpression("order.Total"), new WatchExpression("order.Note", Chars: 4_000)],
            row.Trace!.WatchExpressions);
    }

    /// <summary>Writing omits numbers equal to the defaults and an extent that became empty (only the numbers that were written remain).</summary>
    [Fact]
    public void ToDocument_ShouldWriteOnlyTheNumbersThatDifferFromTheDefaults()
    {
        var row = new ObservationSetRow("src/Shop", 1, new TraceIntent(Enabled: true,
        [
            new WatchExpression("a"),
            new WatchExpression("b", Depth: 0, Elements: 0, Chars: 256, Steps: 10_000),
            new WatchExpression("c", Depth: 2, Elements: 0),
            new WatchExpression("d", Steps: 99),
        ]), Wait: null, null);

        Assert.Equal(
            [new("a"), new("b"), new("c", new TraceValueExtent(Depth: 2)), new("d", Steps: 99)],
            ObservationConfigurationDocumentMapper.ToDocument(row).Trace!.Expressions!);
    }

    /// <summary>An entry without an expression (the old form with only a string cannot be read at the JSON stage; this is the form that omits <c>expression</c>) is rejected with its location.</summary>
    [Fact]
    public void TryToRow_ShouldReject_WhenAnEntryHasNoExpression()
    {
        var document = new ObservationSetRowDocument(Trace: new TraceDocument(Expressions: [new(Extent: new TraceValueExtent(Depth: 1))]));

        Assert.False(ObservationConfigurationDocumentMapper.TryToRow("src/Shop", 12, document, "loc", out _, out var error));
        Assert.Contains("loc.trace.expressions", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryToSet_ShouldDefaultTheNameToTheId()
    {
        Assert.True(ObservationConfigurationDocumentMapper.TryToSet("order-flow", new ObservationSetDocument(), out var set, out var error), error);

        Assert.Equal(("order-flow", "order-flow", (string?)null), (set.Id, set.Name, set.Note));
        Assert.Empty(set.Rows);
    }

    [Fact]
    public void TryToSet_ShouldReadTheRowProjectAndStatementFromTheBody_WithLocation()
    {
        var document = new ObservationSetDocument(Rows: [new ObservationSetRowDocument(Project: "src/Shop", StatementId: 1), new ObservationSetRowDocument(StatementId: 2)]);

        Assert.False(ObservationConfigurationDocumentMapper.TryToSet("order-flow", document, out _, out var error));
        Assert.Equal("sets['order-flow'].rows[1]: project and statementId are required", error);
    }

    [Fact]
    public void TryToScreenshot_ShouldRequireTheProject()
    {
        Assert.False(ObservationConfigurationDocumentMapper.TryToScreenshot(null, new ScreenshotDocument("desktop"), "loc", out _, out var error));
        Assert.Equal("loc: project and target are required", error);

        Assert.True(ObservationConfigurationDocumentMapper.TryToScreenshot("src/Shop", new ScreenshotDocument("desktop"), "loc", out var entry, out error), error);
        Assert.Equal("src/Shop", entry.ProjectStableKey);
    }

    /// <summary>`longEdge` is 160 to 3840. If omitted, it stays null (the default). Outside the range it is rejected with its location.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(160, true)]
    [InlineData(3840, true)]
    [InlineData(159, false)]
    [InlineData(3841, false)]
    [InlineData(0, false)]
    public void TryToScreenshot_ShouldAcceptTheLongEdge_OnlyInsideTheRange(int? longEdge, bool expected)
    {
        var document = new ScreenshotDocument("process", LongEdge: longEdge);

        var accepted = ObservationConfigurationDocumentMapper.TryToScreenshot("src/Shop", document, "loc", out var entry, out var error);

        Assert.Equal(expected, accepted);
        if (accepted)
        {
            Assert.Equal(longEdge, entry!.LongEdge);
            Assert.Equal(longEdge, ObservationConfigurationDocumentMapper.ToDocument(entry).LongEdge);
        }
        else
        {
            Assert.Equal("loc.longEdge: must be between 160 and 3840", error);
        }
    }
}

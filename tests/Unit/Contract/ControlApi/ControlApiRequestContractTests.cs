using System.Text.Json;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Contract.ControlApi;

/// <summary>
/// Pins the shape of the Control API request bodies. Reads the JSON that users write (the expected files) with the product's JSON options (<see cref="ControlApiJson"/>) and checks that it lands in each field.
/// </summary>
public sealed class ControlApiRequestContractTests
{
    [Fact]
    public void InspectRequest_ShouldReadEveryField()
    {
        var request = Read<InspectCommandRequest>("inspect.request.json");

        Assert.Equal(
            (Guid.Parse("aaaaaaaa-1111-4222-8333-444444444444"), "src/Shop.Core", 12, "new Shop.Money(order.Total).Amount"),
            (request.RunId, request.Project, request.StatementId, request.Expression));
    }

    [Fact]
    public void FreezeRequest_ShouldReadNote()
    {
        Assert.Equal("決済の直前でカクついた", Read<FreezeCommandRequest>("freeze.request.json").Note);
    }

    /// <summary>The body of `PUT /api/config/observation/sets/{setId}`: the fields of the set, and every field of a row (with / without an anchor, trace only, wait only, trace switched off (no Locals) with a wait).</summary>
    [Fact]
    public void ObservationSetDocument_ShouldReadEveryField()
    {
        var document = Read<ObservationSetDocument>("config-set.request.json");

        Assert.Equal(("注文の流れ", "Submit から決済まで"), (document.Name, document.Note));
        Assert.Equal(
            [("src/Shop.Web", 12, true, (bool?)null, (string?)null, "合計の確定"), ("src/Shop.Web", 14, false, null, "\"infinite\"", "決済の直前で止める"), ("src/Shop.Core", 20, true, false, "250", null)],
            document.Rows!.Select(row => (row.Project!, row.StatementId!.Value, row.Trace != null, row.Trace?.Enabled, row.Wait?.Ms?.GetRawText(), row.Note)));
        // The expressions: one that omits the extent (summary only), and one that writes every field of the extent
        Assert.Equal(
            [new WatchExpressionDocument("order.Total"), new WatchExpressionDocument("order.Lines", new RealtimeDebugger.Observation.Public.Inspect.TraceValueExtent(Depth: 1, Elements: 10, Chars: 4000), Steps: 20000)],
            document.Rows![0].Trace!.Expressions);
        var anchor = document.Rows[0].Anchor!;
        Assert.Equal(("Pages\\Checkout.razor.cs", "Shop.Web.Pages.Checkout.Submit()", "var total =\n    order.Total;", (int?)0), (anchor.File, anchor.Method, anchor.Text, anchor.Occurrence));
        Assert.Null(document.Rows[1].Anchor);

        // The document that was read is in a form that is accepted as a set as is (the defaults of trace on and Locals captured, finite and infinite waits, normalization of the anchor).
        Assert.True(ObservationConfigurationDocumentMapper.TryToSet("order-flow", document, out var set, out var error), error);
        Assert.Equal(("order-flow", "注文の流れ"), (set.Id, set.Name));
        Assert.Equal(
            [((bool?)true, (bool?)true, (TimeSpan?)null), (null, null, Timeout.InfiniteTimeSpan), (false, false, TimeSpan.FromMilliseconds(250))],
            set.Rows.Select(row => (row.Trace?.Enabled, row.Trace?.RecordLocals, row.Wait)));
        Assert.Equal(new StatementAnchor("Pages/Checkout.razor.cs", "Shop.Web.Pages.Checkout.Submit()", "var total = order.Total;", 0), set.Rows[0].Anchor);
    }

    /// <summary>The body of `PUT /api/config/observation/sets/{setId}/rows/{project}/{statementId}`: the URL holds the project and the statement, and the body can omit them.</summary>
    [Fact]
    public void ObservationSetRowDocument_ShouldReadEveryField_WithTheLocationFromTheUrl()
    {
        var document = Read<ObservationSetRowDocument>("config-row.request.json");

        Assert.Equal(((string?)null, (int?)null, (bool?)null, "2147483647", "合計の確定"), (document.Project, document.StatementId, document.Trace!.Enabled, document.Wait!.Ms?.GetRawText(), document.Note));
        Assert.True(ObservationConfigurationDocumentMapper.TryToRow("src/Shop.Core", 12, document, "sets['default'].rows['src/Shop.Core', 12]", out var row, out var error), error);
        Assert.Equal(("src/Shop.Core", 12, true, (TimeSpan?)ObservationSetRow.MaxFiniteWait), (row.ProjectStableKey, row.StatementId, row.IsTracing, row.Wait));
        Assert.Equal(["new Shop.Money(order.Total).Amount"], row.Expressions);
        Assert.Null(row.Anchor);
    }

    /// <summary>The body of `PUT /api/config/observation/screenshots/{projectStableKey}`: the URL holds the project.</summary>
    [Fact]
    public void ScreenshotDocument_ShouldReadEveryField_WithTheProjectFromTheUrl()
    {
        var document = Read<ScreenshotDocument>("config-screenshot.request.json");

        Assert.Equal(("process", "ホストの窓", (int?)640), (document.Target, document.Note, document.LongEdge));
        Assert.True(ObservationConfigurationDocumentMapper.TryToScreenshot("src/Shop.Web", document, "screenshots['src/Shop.Web']", out var entry, out var error), error);
        Assert.Equal(new ScreenshotEntry("src/Shop.Web", ScreenshotTargetKind.Process, null, "ホストの窓", 640), entry);
    }

    /// <summary>The body of `PUT /api/config/observation/current-set`.</summary>
    [Fact]
    public void CurrentSetRequest_ShouldReadTheSetId()
    {
        Assert.Equal("order-flow", Read<CurrentSetRequest>("config-current-set.request.json").SetId);
    }


    private static T Read<T>(string fileName)
        where T : class
        => JsonSerializer.Deserialize<T>(
               ExpectedFile.Read(ExpectedFile.PathOf("Contract", "ControlApi", "Expected", fileName)),
               ControlApiJson.Options)
           ?? throw new InvalidDataException($"{fileName} was deserialized to null.");
}

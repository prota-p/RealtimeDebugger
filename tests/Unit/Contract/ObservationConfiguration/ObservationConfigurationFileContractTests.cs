using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Contract.ObservationConfiguration;

/// <summary>
/// Pins the shape of the configuration files (`.rtd/config/observation/sets/&lt;id&gt;.json` of an Observation Set, and `current-set.json` and `screenshots.json` outside the sets).
/// People write these files by hand and they are read back across versions, so the whole document is kept as an expected file.
/// </summary>
public sealed class ObservationConfigurationFileContractTests
{
    private const string SetId = "order-flow";

    private static readonly string ExpectedPath = ExpectedFile.PathOf("Contract", "ObservationConfiguration", "Expected", "order-flow.json");

    private static readonly string ExpectedCurrentSetPath = ExpectedFile.PathOf("Contract", "ObservationConfiguration", "Expected", "current-set.json");

    private static readonly string ExpectedScreenshotsPath = ExpectedFile.PathOf("Contract", "ObservationConfiguration", "Expected", "screenshots.json");

    /// <summary>
    /// Every form of a row (trace with expressions, trace only, wait only, trace and wait, finite / infinite / limit waits, trace switched off (the expressions remain), trace without Locals, note only), multiple projects, and the name and note of the set.
    /// </summary>
    private static readonly ObservationSet Sample = new(
        SetId,
        "注文の流れ",
        [
            new ObservationSetRow(
                "src/Shop.Web",
                12,
                // An expression that omits the extent (summary only), and an expression that writes every field of the extent and the steps
                new TraceIntent(Enabled: true, [new WatchExpression("order.Total"), new WatchExpression("order.Lines", Depth: 1, Elements: 10, Chars: 4000, Steps: 20000)]),
                Wait: null,
                new StatementAnchor("Pages/Checkout.razor.cs", "Shop.Web.Pages.Checkout.Submit()", "var total = order.Total;", 0),
                "合計の確定"),
            new ObservationSetRow(
                "src/Shop.Web",
                3,
                TraceIntent.On,
                Wait: null,
                new StatementAnchor("Pages/Cart.razor.cs", "Shop.Web.Pages.Cart.OnInitialized()", "Load();", 1)),
            new ObservationSetRow(
                "src/Shop.Web",
                14,
                Trace: null,
                Timeout.InfiniteTimeSpan,
                new StatementAnchor("Pages/Checkout.razor.cs", "Shop.Web.Pages.Checkout.Submit()", "await payment.PayAsync(order);", 0),
                "決済の直前で止める"),
            new ObservationSetRow(
                "src/Shop.Core",
                0,
                // A trace that does not capture Locals (records only the values of the expressions)
                TraceIntent.Of("new Shop.Money(rule.Rate).Amount") with { RecordLocals = false },
                ObservationSetRow.MaxFiniteWait,
                new StatementAnchor("Pricing/PriceRule.cs", "Shop.Core.Pricing.PriceRule.Apply(Order)", "var rate = rule.Rate;", 0)),
            new ObservationSetRow(
                "src/Shop.Core",
                1,
                Trace: null,
                TimeSpan.FromMilliseconds(1),
                new StatementAnchor("Pricing/PriceRule.cs", "Shop.Core.Pricing.PriceRule.Apply(Order)", "return rate * order.Total;", 0)),
            new ObservationSetRow(
                "src/Shop.Core",
                2,
                TraceIntent.Of("rate") with { Enabled = false },
                TimeSpan.FromMilliseconds(700),
                new StatementAnchor("Pricing/PriceRule.cs", "Shop.Core.Pricing.PriceRule.Apply(Order)", "Log(rate);", 0),
                "切った記録（式は残す）"),
            new ObservationSetRow(
                "src/Shop.Core",
                5,
                Trace: null,
                Wait: null,
                new StatementAnchor("Pricing/PriceRule.cs", "Shop.Core.Pricing.PriceRule.Apply(Order)", "Audit(order);", 0),
                "あとで見る"),
        ],
        "Submit から決済まで");

    /// <summary>The current set, and a `Screenshot` for every kind of target (one per project).</summary>
    private static readonly AcceptedObservationConfiguration ObservationSample = AcceptedObservationConfiguration.FromSets(
        [Sample],
        SetId,
        [
            new ScreenshotEntry("src/Shop.Web", ScreenshotTargetKind.Window, new WindowSelector("Shop - Edge", "msedge"), "購入画面"),
            new ScreenshotEntry("src/Shop.Host", ScreenshotTargetKind.Process, LongEdge: 640),
            new ScreenshotEntry("src/Shop.Core", ScreenshotTargetKind.Desktop),
        ]);

    [Fact]
    public void Serialize_ShouldMatchExpectedDocument()
    {
        ExpectedFile.AssertMatches(ExpectedPath, ObservationConfigurationFileSerializer.Serialize(Sample));
    }

    [Fact]
    public void Deserialize_ShouldReadExpectedDocument_BackToSameSet()
    {
        var deserialized = ObservationConfigurationFileSerializer.Deserialize(SetId, ExpectedFile.Read(ExpectedPath));
        Assert.True(deserialized.TryGetValue(out var restored), deserialized.Reason);

        // Writing normalizes the order, so writing the restored set again turns the same intent into the same document.
        Assert.Equal(ObservationConfigurationFileSerializer.Serialize(Sample), ObservationConfigurationFileSerializer.Serialize(restored));
    }

    [Fact]
    public void SerializeCurrentSet_ShouldMatchExpectedDocument()
    {
        ExpectedFile.AssertMatches(ExpectedCurrentSetPath, ObservationConfigurationFileSerializer.SerializeCurrentSet(ObservationSample));
    }

    [Fact]
    public void SerializeScreenshots_ShouldMatchExpectedDocument()
    {
        ExpectedFile.AssertMatches(ExpectedScreenshotsPath, ObservationConfigurationFileSerializer.SerializeScreenshots(ObservationSample));
    }

    [Fact]
    public void DeserializeOutsideSets_ShouldReadExpectedDocuments_BackToSameIntent()
    {
        var currentSet = ObservationConfigurationFileSerializer.DeserializeCurrentSet(ExpectedFile.Read(ExpectedCurrentSetPath));
        var screenshots = ObservationConfigurationFileSerializer.DeserializeScreenshots(ExpectedFile.Read(ExpectedScreenshotsPath));
        Assert.True(currentSet.TryGetValue(out var restoredCurrentSet), currentSet.Reason);
        Assert.True(screenshots.TryGetValue(out var restoredScreenshots), screenshots.Reason);

        var restored = AcceptedObservationConfiguration.FromSets([Sample], restoredCurrentSet, restoredScreenshots);
        Assert.Equal(ObservationConfigurationFileSerializer.SerializeCurrentSet(ObservationSample), ObservationConfigurationFileSerializer.SerializeCurrentSet(restored));
        Assert.Equal(ObservationConfigurationFileSerializer.SerializeScreenshots(ObservationSample), ObservationConfigurationFileSerializer.SerializeScreenshots(restored));
    }
}

using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>Reading and writing the configuration files (`config/observation/sets/&lt;id&gt;.json` of an Observation Set, and `config/observation/screenshots.json` outside the sets; both have a version).</summary>
public sealed class ObservationConfigurationFileSerializerTests
{
    private static readonly StatementAnchor CheckoutAnchor = new("Services/Checkout.cs", "Shop.Checkout.Handle(Order)", "var total = Sum(order);", 0);

    private static readonly ObservationSet Sample = new(
        "order-flow",
        "注文の流れ",
        [
            new ObservationSetRow("src/Shop", 12, TraceIntent.Of("order.Id", "order.Items.Count"), Wait: null, CheckoutAnchor, "b の通過"),
            new ObservationSetRow("src/Shop", 3, Trace: null, Timeout.InfiniteTimeSpan, AnyAnchor),
            new ObservationSetRow("src/Api", 4, new TraceIntent(Enabled: false, []), TimeSpan.FromMilliseconds(250), AnyAnchor, "遅延"),
        ],
        "Handle から Ship まで");

    [Fact]
    public void RoundTrip_ShouldPreserveTheSet()
    {
        var content = ObservationConfigurationFileSerializer.Serialize(Sample);

        var deserialized = ObservationConfigurationFileSerializer.Deserialize("order-flow", content);
        Assert.True(deserialized.TryGetValue(out var restored), deserialized.Reason);
        Assert.Equal(("order-flow", "注文の流れ", "Handle から Ship まで"), (restored.Id, restored.Name, restored.Note));
        // The rows stay in the order they were placed.
        Assert.Equal(
            [("src/Shop", 12, (bool?)true, (TimeSpan?)null, "b の通過"), ("src/Shop", 3, null, Timeout.InfiniteTimeSpan, null), ("src/Api", 4, false, TimeSpan.FromMilliseconds(250), "遅延")],
            restored.Rows.Select(row => (row.ProjectStableKey, row.StatementId, row.Trace?.Enabled, row.Wait, row.Note)));
        Assert.Equal(["order.Id", "order.Items.Count"], restored.Rows[0].Expressions);
        Assert.Equal(CheckoutAnchor, restored.Rows[0].Anchor);
    }

    [Fact]
    public void Serialize_ShouldKeepRowOrder_AndOmitEmptySections()
    {
        var content = ObservationConfigurationFileSerializer.Serialize(Sample);

        Assert.True(content.IndexOf("\"statementId\": 12", StringComparison.Ordinal) < content.IndexOf("\"statementId\": 3", StringComparison.Ordinal));
        // Empty sections and null fields are not written. Japanese is not \u-escaped. The file name holds the id.
        Assert.Equal(1, content.Split("\"expressions\"").Length - 1);
        Assert.Equal(2, content.Split("\"trace\"").Length - 1);
        Assert.DoesNotContain("null", content);
        Assert.DoesNotContain("\"id\": \"order-flow\"", content);
        Assert.Contains("\"name\": \"注文の流れ\"", content);
        Assert.Contains("\"enabled\": false", content);
        Assert.Contains("\"ms\": \"infinite\"", content);
        Assert.Contains("\"ms\": 250", content);
        Assert.Contains("\"version\": 2", content);
        Assert.Contains("\"text\": \"var total = Sum(order);\"", content);
        Assert.DoesNotContain("screenshots", content);
    }

    [Theory]
    [InlineData("""{ "version": 2 } // comment""", "sets['s']: invalid JSON")]
    [InlineData("""{ "version": 2, }""", "sets['s']: invalid JSON")]
    [InlineData("""{ "version": 1 }""", "sets['s']: unsupported version: 1")]
    [InlineData("""{ "version": 1, "enabled": true }""", "sets['s']: unsupported version: 1")]
    [InlineData("""{ "version": 2, "enabled": true }""", "sets['s']: invalid JSON")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "expressions": ["x"], "note": "n" } ] }""", "sets['s']: invalid JSON")]
    [InlineData("""{ "name": "s" }""", "sets['s']: unsupported version: (missing)")]
    [InlineData("""{ "version": 2, "rows": [ { "statementId": 1 } ] }""", "sets['s'].rows[0]: project and statementId are required")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "anchor": { "file": "A.cs" } } ] }""", "sets['s'].rows[0].anchor: file, method, text and occurrence are required")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "wait": { "ms": 1.5 } } ] }""", "sets['s'].rows[0].wait.ms: must be an integer")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "wait": { "ms": "forever" } } ] }""", "sets['s'].rows[0].wait.ms: must be an integer")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "wait": { } } ] }""", "sets['s'].rows[0].wait.ms: must be an integer")]
    public void Deserialize_ShouldRejectBrokenOrLooseContent_WithLocation(string content, string expectedError)
    {
        var deserialized = ObservationConfigurationFileSerializer.Deserialize("s", content);
        Assert.Equal(ReadStatus.Unreadable, deserialized.Status);
        Assert.StartsWith(expectedError, deserialized.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Deserialize_ShouldAcceptMissingSections_AndDefaultTheName()
    {
        var deserialized = ObservationConfigurationFileSerializer.Deserialize("order-flow", """{ "version": 2 }""");

        Assert.True(deserialized.TryGetValue(out var set), deserialized.Reason);
        Assert.Equal("order-flow", set.Name);
        Assert.Empty(set.Rows);
    }

    [Fact]
    public void Deserialize_ShouldKeepValueValidationToValidator()
    {
        // The form is correct but the values are outside the contract (a row without an anchor, a Wait of 0 ms). The serializer lets them through, and ObservationConfigurationValidator rejects them.
        const string content = """{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "wait": { "ms": 0 } } ] }""";

        var deserialized = ObservationConfigurationFileSerializer.Deserialize("order-flow", content);
        Assert.True(deserialized.TryGetValue(out var set), deserialized.Reason);
        var errors = ObservationConfigurationValidator.Validate(set);
        Assert.Equal(
            [RealtimeDebugger.Observation.Public.ObservationConfiguration.ObservationConfigurationValidationErrorKind.InvalidWait, RealtimeDebugger.Observation.Public.ObservationConfiguration.ObservationConfigurationValidationErrorKind.AnchorUnavailable],
            errors.Select(error => error.Kind));
    }

    [Fact]
    public void OutsideSetsRoundTrip_ShouldPreserveTheCurrentSetAndTheScreenshots()
    {
        var configuration = AcceptedObservationConfiguration.FromSets(
            [Sample],
            Sample.Id,
            [WindowScreenshot("src/Shop", "BlazorApp1 - Edge", "msedge"), new ScreenshotEntry("src/Api", ScreenshotTargetKind.Desktop, Note: "全体", LongEdge: 640)]);

        var currentSet = ObservationConfigurationFileSerializer.DeserializeCurrentSet(ObservationConfigurationFileSerializer.SerializeCurrentSet(configuration));
        var screenshots = ObservationConfigurationFileSerializer.DeserializeScreenshots(ObservationConfigurationFileSerializer.SerializeScreenshots(configuration));

        Assert.True(currentSet.TryGetValue(out var restoredCurrentSet), currentSet.Reason);
        Assert.Equal("order-flow", restoredCurrentSet);
        Assert.True(screenshots.TryGetValue(out var restoredScreenshots), screenshots.Reason);
        Assert.Equal(configuration.Screenshots.Values, restoredScreenshots);
    }

    [Fact]
    public void SerializeCurrentSet_ShouldWriteOnlyTheVersionAndTheCurrentSet()
    {
        var content = ObservationConfigurationFileSerializer.SerializeCurrentSet(AcceptedObservationConfiguration.FromSets(
            [Sample],
            Sample.Id,
            [new ScreenshotEntry("src/Api", ScreenshotTargetKind.Desktop)]));

        Assert.Contains("\"version\": 1", content);
        Assert.Contains("\"currentSet\": \"order-flow\"", content);
        Assert.DoesNotContain("screenshots", content);
    }

    [Fact]
    public void SerializeScreenshots_ShouldOrderScreenshotsByProject_AndOmitEmptyFields()
    {
        var content = ObservationConfigurationFileSerializer.SerializeScreenshots(AcceptedObservationConfiguration.FromSets(
            [Sample],
            Sample.Id,
            [WindowScreenshot("src/Shop", "BlazorApp1 - Edge"), new ScreenshotEntry("src/Api", ScreenshotTargetKind.Desktop)]));

        Assert.True(content.IndexOf("\"src/Api\"", StringComparison.Ordinal) < content.IndexOf("\"src/Shop\"", StringComparison.Ordinal));
        Assert.Contains("\"version\": 1", content);
        Assert.DoesNotContain("currentSet", content);
        // The target of a `Screenshot` is written with the spelling table (ScreenshotTargetNames), not the enum name.
        Assert.Contains("\"target\": \"window\"", content);
        Assert.Contains("\"titleContains\": \"BlazorApp1 - Edge\"", content);
        Assert.DoesNotContain("null", content);
    }

    [Fact]
    public void DeserializeCurrentSet_ShouldDefaultTheCurrentSet_WhenOmitted()
    {
        var deserialized = ObservationConfigurationFileSerializer.DeserializeCurrentSet("""{ "version": 1 }""");

        Assert.True(deserialized.TryGetValue(out var currentSetId), deserialized.Reason);
        Assert.Equal(ObservationSet.DefaultId, currentSetId);
    }

    [Theory]
    [InlineData("""{ "version": 1 } // comment""", "current-set: invalid JSON")]
    [InlineData("""{ "version": 2 }""", "current-set: unsupported version: 2")]
    [InlineData("""{ "version": 1, "current": "s" }""", "current-set: invalid JSON")]
    [InlineData("""{ "currentSet": "s" }""", "current-set: unsupported version: (missing)")]
    // A field of the other file is a misspelling here (the two files do not share fields).
    [InlineData("""{ "version": 1, "screenshots": {} }""", "current-set: invalid JSON")]
    public void DeserializeCurrentSet_ShouldRejectBrokenContent_WithLocation(string content, string expectedError)
    {
        var deserialized = ObservationConfigurationFileSerializer.DeserializeCurrentSet(content);
        Assert.Equal(ReadStatus.Unreadable, deserialized.Status);
        Assert.StartsWith(expectedError, deserialized.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "version": 2 }""", "screenshots: unsupported version: 2")]
    [InlineData("""{ "version": 1, "currentSet": "s" }""", "screenshots: invalid JSON")]
    [InlineData("""{ "version": 1, "screenshots": { "apps/App": { "window": { "titleContains": "App" } } } }""", "screenshots['apps/App']: project and target are required")]
    [InlineData("""{ "version": 1, "screenshots": { "apps/App": { "target": "monitor" } } }""", "screenshots['apps/App'].target: must be one of")]
    [InlineData("""{ "version": 1, "screenshots": { "apps/App": { "target": "window", "window": { "processName": "msedge" } } } }""", "screenshots['apps/App'].window.titleContains: must be a non-empty string")]
    public void DeserializeScreenshots_ShouldRejectBrokenContent_WithLocation(string content, string expectedError)
    {
        var deserialized = ObservationConfigurationFileSerializer.DeserializeScreenshots(content);
        Assert.Equal(ReadStatus.Unreadable, deserialized.Status);
        Assert.StartsWith(expectedError, deserialized.Reason, StringComparison.Ordinal);
    }
}

using RealtimeDebugger.Tests.Fixtures.Protocol;
using System.Text.Json;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Protocol;

public sealed class ProjectInstrumentationMapSerializerTests
{
    /// <summary>It is empty in a build without a `.rtd/` root. Empty means "cannot be named", not corruption.</summary>
    [Fact]
    public void Serialize_ShouldAcceptEmptyProjectStableKey_AsMarkerAbsent()
    {
        var map = InstrumentationMapFactory.Map(projectStableKey: string.Empty);

        var json = ProjectInstrumentationMapSerializer.Serialize(map);

        Assert.Equal(string.Empty, ProjectInstrumentationMapSerializer.Deserialize(json)!.ProjectStableKey);
    }

    [Fact]
    public void Serialize_ShouldRejectInvalidProjectStableKey()
    {
        var map = InstrumentationMapFactory.Map(projectStableKey: "src/../App");

        Assert.Throws<InvalidDataException>(() => ProjectInstrumentationMapSerializer.Serialize(map));
    }

    [Fact]
    public void Deserialize_ShouldRejectInvalidProjectStableKey()
    {
        var json = JsonWith(("ProjectStableKey", "\"/src/App\""));

        Assert.Throws<InvalidDataException>(() => ProjectInstrumentationMapSerializer.Deserialize(json));
    }

    [Fact]
    public void RoundTrip_ShouldPreserveEveryField()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Program.cs", [InstrumentationMapFactory.Method("Main", 0)], new string('a', 64))],
            statements: [InstrumentationMapFactory.Statement(startLine: 12, locals: [InstrumentationMapFactory.Local("total", 0)])],
            staticTypes: ["System.Int32, System.Runtime"]);

        var roundTripped = ProjectInstrumentationMapSerializer.Deserialize(ProjectInstrumentationMapSerializer.Serialize(map))!;

        Assert.Equal(map.BuildId, roundTripped.BuildId);
        Assert.Equal(new string('a', 64), roundTripped.FileMappings.Single().ContentSha256);
        Assert.Equal("Main", roundTripped.FileMappings.Single().MethodMappings.Single().MethodName);
        Assert.Equal(12, roundTripped.StatementMappings.Single().Span.StartLine);
        Assert.Equal(0, roundTripped.StatementMappings.Single().Locals.Single().StaticTypeId);
        Assert.Equal(["System.Int32, System.Runtime"], roundTripped.StaticTypes);
    }

    /// <summary>
    /// A missing property must not turn into a default value. If a missing one were accepted as an empty string or an empty collection,
    /// a corrupted Map would pass as "a Map with normal default values".
    /// </summary>
    [Theory]
    [InlineData("BuildId")]
    [InlineData("ProjectStableKey")]
    [InlineData("ProjectName")]
    [InlineData("ProjectAbsolutePath")]
    [InlineData("FileMappings")]
    [InlineData("StatementMappings")]
    [InlineData("LoopMappings")]
    [InlineData("LoopUnanalyzedEntryStatementIds")]
    [InlineData("StaticTypes")]
    public void Deserialize_ShouldReject_WhenRootPropertyIsMissing(string missingProperty)
    {
        var json = JsonWithout(missingProperty);

        var exception = Assert.Throws<JsonException>(() => ProjectInstrumentationMapSerializer.Deserialize(json));

        Assert.Contains(missingProperty, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>A Map whose file mapping has no hash cannot be read (treated the same as corruption; a rebuild fixes it).</summary>
    [Fact]
    public void Deserialize_ShouldReject_WhenFileMappingHasNoContentHash()
    {
        var json = JsonWith(("FileMappings", """[ { "FileRelativePath": "Program.cs", "MethodMappings": [] } ]"""));

        var exception = Assert.Throws<JsonException>(() => ProjectInstrumentationMapSerializer.Deserialize(json));

        Assert.Contains("ContentSha256", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>A variable whose type cannot be pointed to (a type containing type parameters) is written as null (a record of "the type cannot be pointed to", not "there is no value").</summary>
    [Fact]
    public void Deserialize_ShouldAcceptNullStaticTypeId()
    {
        var json = JsonWith(
            ("FileMappings", OneFileWithOneMethod),
            ("StatementMappings", """
            [ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 },
                "Locals": [ { "Name": "value", "StaticTypeId": null } ] } ]
            """));

        var map = ProjectInstrumentationMapSerializer.Deserialize(json)!;

        Assert.Null(map.StatementMappings.Single().Locals.Single().StaticTypeId);
    }

    /// <summary>A Map with a variable that has no static type number cannot be read (treated the same as corruption; a rebuild fixes it).</summary>
    [Fact]
    public void Deserialize_ShouldReject_WhenLocalHasNoStaticTypeId()
    {
        var json = JsonWith(("StatementMappings", """
            [ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 },
                "Locals": [ { "Name": "total", "StaticTypeName": "System.Int32, System.Runtime" } ] } ]
            """));

        var exception = Assert.Throws<JsonException>(() => ProjectInstrumentationMapSerializer.Deserialize(json));

        Assert.Contains("StaticTypeId", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// required checks only whether the key exists. Null values, numbers pointing outside a table, and malformed hashes are rejected at the reading entrance
    /// (so that readers never silently skip or truncate them; the project of a rejected Map is not registered, and the debugger puts a mark on the run).
    /// </summary>
    [Theory]
    [InlineData("ProjectName", "null", "ProjectName")]
    [InlineData("StaticTypes", "[ null ]", "StaticTypes[0]")]
    [InlineData("FileMappings", """[ { "FileRelativePath": "A.cs", "ContentSha256": "abc", "MethodMappings": [] } ]""", "ContentSha256")]
    [InlineData("FileMappings", """[ { "FileRelativePath": "A.cs", "ContentSha256": "", "MethodMappings": [ { "MethodName": null, "StatementId": 0 } ] } ]""", "MethodName")]
    [InlineData("StatementMappings", """[ { "FileId": 1, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "FileId")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 1, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "MethodId")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": 1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "ExecutionNodeEntryStatementId")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [ { "Name": null, "StaticTypeId": null } ] } ]""", "Name")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [ { "Name": "x", "StaticTypeId": 0 } ] } ]""", "StaticTypeId")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 0, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "span has no lines")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 3, "EndLine": 2, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "span has no lines")]
    [InlineData("StatementMappings", """[ { "FileId": 0, "MethodId": 0, "ExecutionNodeEntryStatementId": -1, "LoopId": 0, "Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]""", "LoopId is out of range")]
    [InlineData("LoopMappings", """[ { "HeadStatementId": 0, "ParentLoopId": -1 } ]""", "HeadStatementId is out of range")]
    [InlineData("LoopMappings", "[ null ]", "LoopMappings[0]")]
    [InlineData("LoopUnanalyzedEntryStatementIds", "[ 0 ]", "LoopUnanalyzedEntryStatementIds entry")]
    public void Deserialize_ShouldReject_MalformedValues(string property, string value, string expectedInMessage)
    {
        var overrides = property == "FileMappings"
            ? new[] { (property, value) }
            : new[] { ("FileMappings", OneFileWithOneMethod), (property, value) };

        var exception = Assert.Throws<InvalidDataException>(() => ProjectInstrumentationMapSerializer.Deserialize(JsonWith(overrides)));

        Assert.Contains(expectedInMessage, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>The parent of a loop is only a number before its own (at runtime, the slots of the inner loops are reset together on the premise of this order). A Map pointing to itself or a later one is rejected.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-2)]
    public void Deserialize_ShouldReject_WhenLoopParentDoesNotPrecedeIt(int parentLoopId)
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("A.cs")],
            statements: [InstrumentationMapFactory.Statement(methodId: -1)],
            loops: [InstrumentationMapFactory.Loop(0, parentLoopId)]);

        var exception = Assert.Throws<InvalidDataException>(() => ProjectInstrumentationMapSerializer.Serialize(map));

        Assert.Contains("ParentLoopId", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>The loop table (head statement, parent), the loop numbers of statements, and the methods that could not be analyzed are the same after writing and reading.</summary>
    [Fact]
    public void RoundTrip_ShouldPreserveLoops()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("A.cs")],
            statements: [InstrumentationMapFactory.Statement(methodId: -1), InstrumentationMapFactory.Statement(methodId: -1, loopId: 0), InstrumentationMapFactory.Statement(methodId: -1, loopId: 1)],
            loops: [InstrumentationMapFactory.Loop(1), InstrumentationMapFactory.Loop(2, 0)],
            loopUnanalyzedEntryStatementIds: [0]);

        var roundTripped = ProjectInstrumentationMapSerializer.Deserialize(ProjectInstrumentationMapSerializer.Serialize(map))!;

        Assert.Equal([(1, -1), (2, 0)], roundTripped.LoopMappings.Select(loop => (loop.HeadStatementId, loop.ParentLoopId)));
        Assert.Equal([-1, 0, 1], roundTripped.StatementMappings.Select(statement => statement.LoopId));
        Assert.Equal([0], roundTripped.LoopUnanalyzedEntryStatementIds);
    }

    /// <summary>An empty hash is accepted as "there is no build-time hash" ("cannot be compared" in the drift check). A MethodId of -1 is a statement that belongs to no method.</summary>
    [Fact]
    public void Deserialize_ShouldAccept_EmptyHashAndStatementOutsideMethods()
    {
        var json = JsonWith(
            ("FileMappings", """[ { "FileRelativePath": "A.cs", "ContentSha256": "", "MethodMappings": [] } ]"""),
            ("StatementMappings", """[ { "FileId": 0, "MethodId": -1, "ExecutionNodeEntryStatementId": -1, "LoopId": -1,"Span": { "StartLine": 1, "EndLine": 1, "StartColumn": 0, "EndColumn": 0 }, "Locals": [] } ]"""));

        var map = ProjectInstrumentationMapSerializer.Deserialize(json)!;

        Assert.Equal(-1, map.StatementMappings.Single().MethodId);
    }

    private const string OneFileWithOneMethod = """
        [ { "FileRelativePath": "A.cs", "ContentSha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "MethodMappings": [ { "MethodName": "Run", "StatementId": 0 } ] } ]
        """;

    private static readonly (string Name, string Value)[] MinimalProperties =
    [
        ("BuildId", "\"11111111-1111-1111-1111-111111111111\""),
        ("ProjectStableKey", "\"src/App\""),
        ("ProjectName", "\"App\""),
        ("ProjectAbsolutePath", "\"C:\\\\repo\\\\src\\\\App\""),
        ("FileMappings", "[]"),
        ("StatementMappings", "[]"),
        ("LoopMappings", "[]"),
        ("LoopUnanalyzedEntryStatementIds", "[]"),
        ("StaticTypes", "[]"),
    ];

    private static string JsonWithout(string omittedProperty) =>
        Compose(MinimalProperties.Where(property => property.Name != omittedProperty));

    private static string JsonWith(params (string Name, string Value)[] overrides) =>
        Compose(MinimalProperties.Select(property =>
            overrides.FirstOrDefault(o => o.Name == property.Name) is { Name: not null } replacement
                ? replacement
                : property));

    private static string Compose(IEnumerable<(string Name, string Value)> properties) =>
        $"{{ {string.Join(", ", properties.Select(property => $"\"{property.Name}\": {property.Value}"))} }}";
}

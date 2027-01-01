using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.ExternalShape;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of the marks of an External Shape (RTD1901, RTD1902) and the docs of its fields (RTD1903, RTD1904) (Analyzer self-tests).</summary>
public class ExternalShapeAnalyzerSelfTests
{
    /// <summary>Attribute of an External Shape (a module holds it as an internal type. The Analyzer checks by name).</summary>
    private const string ShapeStub = """

        namespace RealtimeDebugger.Governance
        {
            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Enum)]
            internal sealed class ExternalShapeAttribute : System.Attribute { }
        }
        """;

    [Fact]
    public async Task Marks_ShouldPassMarkedShapesAndLibraryTypes()
    {
        const string Source = """
            using System.Text.Json;
            using RealtimeDebugger.Governance;

            [ExternalShape] internal sealed record Line(string Name, IReadOnlyList<Value> Values, Kind? Kind, Dictionary<string, Guid> Ids);
            [ExternalShape] internal sealed record Value(string Text);
            [ExternalShape] internal enum Kind { A }

            internal static class Formatter
            {
                public static string Write(Line line) => JsonSerializer.Serialize(line);
                public static string WriteText(string text) => JsonSerializer.Serialize(text);
                public static Line? Read(string json) => JsonSerializer.Deserialize<Line>(json);
                public static string Forwarded() => Serialize(new Value("x"));
                private static string Serialize<T>(T record) => JsonSerializer.Serialize(record);
            }
            """;

        Assert.Empty(await RunOnModuleAsync(new ExternalShapeMarkAnalyzer(), Source + ShapeStub));
    }

    [Fact]
    public async Task Marks_ShouldStopUnmarkedShapesAtTheEntryAndInFields()
    {
        const string Source = """
            using System.Text.Json;
            using RealtimeDebugger.Governance;

            [ExternalShape] internal sealed record Line(string Name, IReadOnlyList<Value?> Values);
            internal sealed record Value(string Text);
            internal sealed record Loose(int Count);

            internal static class Formatter
            {
                public static string Write(Loose loose) => JsonSerializer.Serialize(loose);
                public static Loose[]? ReadAll(string json) => JsonSerializer.Deserialize<Loose[]>(json);
                public static string Forwarded() => Serialize(new Loose(1));
                private static string Serialize<T>(T record) => JsonSerializer.Serialize(record);
            }
            """;

        var diagnostics = await RunOnModuleAsync(new ExternalShapeMarkAnalyzer(), Source + ShapeStub);
        Assert.Equal(
            [
                (GovernanceRules.ExternalShape.MemberTypeMarked.Id, "Unmarked type of Line.Values: Value"),
                (GovernanceRules.ExternalShape.SerializedTypeMarked.Id, "Unmarked type used as JSON: Loose"),
                (GovernanceRules.ExternalShape.SerializedTypeMarked.Id, "Unmarked type used as JSON: Loose"),
                (GovernanceRules.ExternalShape.SerializedTypeMarked.Id, "Unmarked type used as JSON: Loose"),
            ],
            diagnostics.Select(diagnostic => (diagnostic.Id, Reason(diagnostic))));
    }

    [Fact]
    public async Task Docs_ShouldPassEveryFieldAndValueWithAMeaning()
    {
        const string Source = """
            using RealtimeDebugger.Governance;

            /// <summary>A line.</summary>
            /// <param name="Name">The name.</param>
            /// <param name="Tick">Points to the meaning written on the original type: <see cref="Kind.A"/></param>
            [ExternalShape] internal sealed record Line(string Name, ulong Tick)
            {
                /// <summary>A property in the body.</summary>
                public int Extra { get; init; }
            }

            [ExternalShape]
            internal enum Kind
            {
                /// <summary>Value A.</summary>
                A,
            }
            """;

        Assert.Empty(await RunOnModuleAsync(new ExternalShapeDocAnalyzer(), Source + ShapeStub));
    }

    [Fact]
    public async Task Docs_ShouldStopMissingAndLongMeanings()
    {
        var longDoc = new string('x', GovernanceRules.ExternalShape.MaxMemberDocChars + 1);
        var source = $$"""
            using RealtimeDebugger.Governance;

            /// <summary>A line.</summary>
            /// <param name="Name">{{longDoc}}</param>
            [ExternalShape] internal sealed record Line(string Name, ulong Tick)
            {
                public int Extra { get; init; }
            }

            [ExternalShape]
            internal enum Kind
            {
                /// <summary>Value A.</summary>
                A,
                B,
            }
            """;

        var diagnostics = await RunOnModuleAsync(new ExternalShapeDocAnalyzer(), source + ShapeStub);
        Assert.Equal(
            [
                (GovernanceRules.ExternalShape.MembersDocumented.Id, "Fields or values of Line without a doc: Tick, Extra"),
                (GovernanceRules.ExternalShape.ShortMemberDocs.Id, $"The doc of Line.Name has {GovernanceRules.ExternalShape.MaxMemberDocChars + 1} characters (limit {GovernanceRules.ExternalShape.MaxMemberDocChars})"),
                (GovernanceRules.ExternalShape.MembersDocumented.Id, "Fields or values of Kind without a doc: B"),
            ],
            diagnostics.Select(diagnostic => (diagnostic.Id, Reason(diagnostic))));
    }

    [Fact]
    public async Task ExternalShapeRules_ShouldNotApplyToTestCode()
    {
        const string Source = """
            using System.Text.Json;
            using RealtimeDebugger.Governance;

            [ExternalShape] internal sealed record Line(string Name);
            internal sealed record Loose(int Count);
            internal static class Formatter { public static string Write(Loose loose) => JsonSerializer.Serialize(loose); }
            """;

        Assert.Empty(await RunAsync(new ExternalShapeMarkAnalyzer(), Source + ShapeStub));
        Assert.Empty(await RunAsync(new ExternalShapeDocAnalyzer(), Source + ShapeStub));
    }
}

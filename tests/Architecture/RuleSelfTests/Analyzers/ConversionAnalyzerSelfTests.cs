using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Conversion;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>
/// Allowed and forbidden examples of static in the folders of pure functions (RTD1201, RTD1401, RTD1403) and not throwing there (RTD1402, RTD1404), signs of a decision in Conversion (RTD1202), and the folder where messages are constructed (RTD1203) (Analyzer self-tests).
/// </summary>
public class ConversionAnalyzerSelfTests
{
    private const string ConversionPath = "/repo/src/Observation/Application/Conversion/SampleConverter.cs";
    private const string ProjectionPath = "/repo/src/UI/Projections/SampleProjection.cs";
    private const string OperationMenuPath = "/repo/src/UI/Operations/Menus/SampleOperations.cs";

    /// <summary>Execution of an Object Operation (has state. Outside the folder of the operation lists).</summary>
    private const string OperationPath = "/repo/src/UI/Operations/SampleOperations.cs";
    private const string OutsidePath = "/repo/src/Observation/Application/Sample.cs";

    /// <summary>Places only the shape of a protobuf message (an implementation of <c>Google.Protobuf.IMessage</c>) in the snippet.</summary>
    private const string MessageStub = """

        namespace Google.Protobuf { public interface IMessage { } }
        public sealed class SampleMessage : Google.Protobuf.IMessage { }
        """;

    [Fact]
    public async Task Projections_ShouldNotThrow()
    {
        const string Source = """
            internal static class SampleProjection
            {
                public static int Statement(int value)
                {
                    if (value < 0)
                        throw new System.ArgumentOutOfRangeException(nameof(value));
                    return value;
                }

                public static int Expression(int kind) => kind switch
                {
                    0 => 1,
                    _ => throw new System.InvalidOperationException(),
                };

                public static int Fallback(int kind) => kind == 0 ? 1 : 0;
            }
            """;

        var analyzer = new ProjectionNoThrowAnalyzer();
        var diagnostics = await RunOnModuleAsync(analyzer, Source, ProjectionPath);

        Assert.Equal(["throw statement", "throw expression"], diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Ui.ProjectionsDoNotThrow.Id, diagnostic.Id));

        var menus = await RunOnModuleAsync(analyzer, Source, OperationMenuPath);
        Assert.Equal(["throw statement", "throw expression"], menus.Select(Reason));
        Assert.All(menus, diagnostic => Assert.Equal(GovernanceRules.Ui.OperationMenusDoNotThrow.Id, diagnostic.Id));

        Assert.Empty(await RunOnModuleAsync(analyzer, Source, OutsidePath));
        Assert.Empty(await RunOnModuleAsync(analyzer, Source, OperationPath));
    }

    [Fact]
    public async Task StaticFolder_ShouldRequireStatic_InConversionAndProjections()
    {
        const string Source = """
            internal static class PureConverter { }
            internal sealed class StatefulConverter { internal sealed class NestedIsFine { } }
            """;

        var analyzer = new StaticFolderAnalyzer();
        var conversion = Assert.Single(await RunOnModuleAsync(analyzer, Source, ConversionPath));
        Assert.Equal(GovernanceRules.Conversion.StaticOnly.Id, conversion.Id);
        Assert.Equal("Non-static class: StatefulConverter", Reason(conversion));

        var projection = Assert.Single(await RunOnModuleAsync(analyzer, Source, ProjectionPath));
        Assert.Equal(GovernanceRules.Ui.ProjectionsStatic.Id, projection.Id);

        var menu = Assert.Single(await RunOnModuleAsync(analyzer, Source, OperationMenuPath));
        Assert.Equal(GovernanceRules.Ui.OperationMenusStatic.Id, menu.Id);

        Assert.Empty(await RunOnModuleAsync(analyzer, Source, OutsidePath));
        Assert.Empty(await RunOnModuleAsync(analyzer, Source, OperationPath));
    }

    [Fact]
    public async Task DecisionMarker_ShouldDistinguish_StructuralMappingFromDecision()
    {
        const string StructuralMapping = """
            internal static class SampleConverter
            {
                public static int Convert(string? value)
                {
                    if (value == null) throw new System.ArgumentNullException(nameof(value));
                    var list = new List<int>();
                    list.EnsureCapacity(value.Length);
                    return value.Length == 0 ? 0 : value.Length;
                }
            }
            """;
        const string BusinessValidation = """
            internal static class SampleConverter
            {
                public static int Convert(int value)
                {
                    ValidateInput(value);
                    if (value < 0) throw new System.IO.InvalidDataException();
                    return value;
                }

                private static void ValidateInput(int value) { }
            }
            """;
        const string StatefulDependency = """
            internal sealed class ProcessRepository
            {
                public object GetAll() => new();
            }

            internal static class SampleConverter
            {
                public static object Convert(ProcessRepository repository) => repository.GetAll();
            }
            """;

        var analyzer = new DecisionMarkerAnalyzer();
        Assert.Empty(await RunOnModuleAsync(analyzer, StructuralMapping, ConversionPath));
        Assert.Equal(
            ["Decision method call: ValidateInput", "throw other than ArgumentNullException: InvalidDataException", "Decision method declaration: ValidateInput"],
            (await RunOnModuleAsync(analyzer, BusinessValidation, ConversionPath)).Select(Reason));
        Assert.Contains(
            "Reference to state or a use case collaborator: ProcessRepository",
            (await RunOnModuleAsync(analyzer, StatefulDependency, ConversionPath)).Select(Reason));

        // Outside Conversion is where use cases are placed, so decisions are allowed
        Assert.Empty(await RunOnModuleAsync(analyzer, BusinessValidation, OutsidePath));
    }

    /// <summary>Judged by symbol, so a value that only looks like a Service by name, and a fully qualified argument guard exception, are not affected.</summary>
    [Fact]
    public async Task DecisionMarker_ShouldIgnore_LookalikesAndQualifiedArgumentGuard()
    {
        const string Source = """
            internal static class SampleConverter
            {
                public static int Convert(string messageService) => messageService.Length;

                public static int Guard(string? value) =>
                    value is null ? throw new global::System.ArgumentNullException(nameof(value)) : value.Length;
            }
            """;

        Assert.Empty(await RunOnModuleAsync(new DecisionMarkerAnalyzer(), Source, ConversionPath));
    }

    [Fact]
    public async Task MessageConstruction_ShouldBeConfined_ToConversion()
    {
        const string Construction = """
            internal static class Sample
            {
                public static object Create() => new SampleMessage();
                public static SampleMessage CreateTargetTyped() => new();
            }
            """ + MessageStub;

        const string Converter = "internal static class SampleConverter { }";

        var analyzer = new MessageConstructionAnalyzer();
        Assert.Empty(await RunOnModuleAsync(analyzer, Construction, ConversionPath));
        var diagnostics = await RunAsync(analyzer, [(Construction, OutsidePath), (Converter, ConversionPath)], ModuleAssemblyName);
        Assert.Equal(["Constructed type: SampleMessage", "Constructed type: SampleMessage"], diagnostics.Select(Reason));
    }

    /// <summary>Not applied to modules without Conversion (such as Protocol, which defines the messages).</summary>
    [Fact]
    public async Task MessageConstruction_ShouldIgnore_ModulesWithoutConversion()
    {
        const string Construction = "internal static class Sample { public static object Create() => new SampleMessage(); }" + MessageStub;

        Assert.Empty(await RunOnModuleAsync(new MessageConstructionAnalyzer(), Construction, OutsidePath));
    }
}

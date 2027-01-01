using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>
/// Allowed and forbidden examples of the conventions for test code (RTD1603 to 1610) (Analyzer self-tests). The layer is decided by the path of the source (<c>tests/&lt;layer&gt;/</c>).
/// </summary>
public class TestCodeAnalyzerSelfTests
{
    private const string UnitPath = "/repo/tests/Unit/Sample/SampleTests.cs";
    private const string IntegrationPath = "/repo/tests/Integration/Sample/SampleTests.cs";
    private const string BrowserPath = "/repo/tests/Browser/SampleTests.cs";
    private const string RealEnvironmentPath = "/repo/tests/RealEnvironment/SampleTests.cs";
    private const string GovernancePath = "/repo/tests/Architecture/Docs/SampleTests.cs";
    private const string PlatformUnitPath = "/repo/tests/Platforms/Windows/Unit/SampleTests.cs";
    private const string PlatformRealEnvironmentPath = "/repo/tests/Platforms/Windows/RealEnvironment/SampleTests.cs";
    private const string LinkedSourcePath = "/repo/src/Sample/Sample.cs";

    [Fact]
    public async Task MethodName_ShouldRequireShouldResult_AtAnyPosition()
    {
        const string Source = """
            using Xunit;

            public class SampleTests
            {
                [Fact] public void Target_ShouldDoIt_WhenReady() { }
                [Fact] public void Target_WhenReady_ShouldDoIt() { }
                [Theory, InlineData(1)] public void Target_ShouldDoIt(int x) { }
                [Fact(Explicit = true)] public void Target_ShouldDoIt_Explicitly() { }
                public void Helper_WithoutShould() { }

                [Fact] public void Target_Covered_WritesImages() { }
                [Theory, InlineData(1)] public void Target_Shouldnt_BeLowercase(int x) { }
            }
            """;

        var analyzer = new TestMethodNameAnalyzer();
        Assert.Equal(
            ["Target_Covered_WritesImages: no result (_Should + a word starting with an uppercase letter)", "Target_Shouldnt_BeLowercase: no result (_Should + a word starting with an uppercase letter)"],
            (await RunAsync(analyzer, Source, path: UnitPath)).Select(Reason));
        // Not applied outside tests/ (src source linked into the unit tests)
        Assert.Empty(await RunAsync(analyzer, Source, path: LinkedSourcePath));
    }

    [Fact]
    public async Task FileLength_ShouldAllowUpToLimit_AndReportLineCount()
    {
        var atLimit = string.Concat(Enumerable.Repeat("// line\n", GovernanceRules.TestCode.MaxFileLines));
        var overLimit = atLimit + "// line\n";

        var analyzer = new FileLengthAnalyzer();
        Assert.Empty(await RunAsync(analyzer, atLimit, path: UnitPath));
        var diagnostic = Assert.Single(await RunAsync(analyzer, overLimit, path: UnitPath));
        Assert.Equal($"{GovernanceRules.TestCode.MaxFileLines + 1} lines (limit {GovernanceRules.TestCode.MaxFileLines})", Reason(diagnostic));
    }

    private const string PartWithTest = """
        using Xunit;

        public partial class SampleTests { [Fact] public void A_ShouldDoIt() { } }
        """;

    private const string PartWithoutTest = "public partial class SampleTests { private static void Helper() { } }";

    [Fact]
    public async Task ClassInOneFile_ShouldReportOnce_WhenTestClassIsDeclaredInTwoFiles()
    {
        const string SecondPath = "/repo/tests/Unit/Sample/SampleTests.More.cs";
        const string PartWithAnotherTest = """
            using Xunit;

            public partial class SampleTests { [Fact] public void B_ShouldDoIt() { } }
            """;

        foreach (var second in new[] { PartWithAnotherTest, PartWithoutTest })
        {
            var diagnostic = Assert.Single(await RunAsync(
                new TestClassInOneFileAnalyzer(), [(PartWithTest, UnitPath), (second, SecondPath)], TestAssemblyName));
            Assert.Equal("SampleTests: declared in 2 files (SampleTests.More.cs, SampleTests.cs)", Reason(diagnostic));
        }
    }

    [Fact]
    public async Task ClassInOneFile_ShouldAllowPartial_WhenOnlyOneFileIsWrittenByHand()
    {
        var analyzer = new TestClassInOneFileAnalyzer();
        Assert.Empty(await RunAsync(analyzer, PartWithTest, path: UnitPath));
        Assert.Empty(await RunAsync(analyzer, PartWithTest + "\n" + PartWithoutTest, path: UnitPath));
        // The other part is the output of a source generator
        Assert.Empty(await RunAsync(
            analyzer, [(PartWithTest, UnitPath), (PartWithoutTest, "/repo/tests/Unit/obj/RegexGenerator.g.cs")], TestAssemblyName));
    }

    [Fact]
    public async Task ClassInOneFile_ShouldNotApply_ToNonTestClassesAndOutsideTests()
    {
        var analyzer = new TestClassInOneFileAnalyzer();
        Assert.Empty(await RunAsync(
            analyzer,
            [(PartWithoutTest, UnitPath), ("public partial class SampleTests { }", "/repo/tests/Unit/Sample/SampleTests.More.cs")],
            TestAssemblyName));
        Assert.Empty(await RunAsync(
            analyzer, [(PartWithTest, LinkedSourcePath), (PartWithoutTest, "/repo/src/Sample/Sample.More.cs")], TestAssemblyName));
    }

    [Theory]
    [InlineData("Unit/UI/State", "Unit.UI.State")]
    [InlineData("Harness", "Harness")]
    [InlineData("Platforms/Windows/Unit", "Platforms.Windows.Unit")]
    [InlineData("Architecture/Governance/Core", "Architecture.Governance.Core")]
    [InlineData("Architecture/Docs", "Architecture.Docs")]
    public async Task NamespaceMatchesFolder_ShouldAllowOnlyTheNamespaceOfTheFolder(string folder, string expected)
    {
        var analyzer = new NamespaceFolderAnalyzer();
        var path = $"/repo/tests/{folder}/Sample.cs";
        var root = $"{nameof(RealtimeDebugger)}.{nameof(Tests)}";

        Assert.Empty(await RunAsync(analyzer, $"namespace {root}.{expected}; public class Sample {{ }}", path: path));
        var diagnostic = Assert.Single(await RunAsync(analyzer, $"namespace {root}.{expected}.Other; public class Sample {{ }}", path: path));
        Assert.Equal($"namespace {root}.{expected}.Other: the folder tests/{folder} gives {root}.{expected}", Reason(diagnostic));
    }

    [Fact]
    public async Task NamespaceMatchesFolder_ShouldReportEachNamespace_WhenFileHasSeveral()
    {
        const string Source = """
            namespace RealtimeDebugger.Tests
            {
                namespace Unit.Sample { public class Allowed { } }
                namespace Unit.Banned { public delegate void First(); }
            }

            namespace Elsewhere { public enum Second { } }
            """;

        Assert.Equal(
            ["namespace RealtimeDebugger.Tests.Unit.Banned", "namespace Elsewhere"],
            (await RunAsync(new NamespaceFolderAnalyzer(), Source, path: UnitPath)).Select(diagnostic => Reason(diagnostic).Split(':')[0]));
    }

    [Theory]
    [InlineData("/repo/tests/Debuggees/SampleApp/Sample.cs", 0)]
    [InlineData("/repo/tests/Fixtures/Transformation/Corpus/Sample.cs", 0)]
    [InlineData("/repo/tests/Fixtures/Transformation/Corpus/Nested/Sample.cs", 0)]
    [InlineData(LinkedSourcePath, 0)]
    [InlineData("/repo/tests/Unit/../../src/Sample/Sample.cs", 0)]
    [InlineData("/repo/tests/Fixtures/Transformation/Sample.cs", 1)]
    [InlineData("/repo/tests/Fixtures/Transformation/CorpusOther/Sample.cs", 1)]
    public async Task NamespaceMatchesFolder_ShouldSkipOnlyUserShapedCode(string path, int expected) =>
        Assert.Equal(expected, (await RunAsync(new NamespaceFolderAnalyzer(), "namespace UserCode; public class Sample { }", path: path)).Count);

    [Fact]
    public async Task NamespaceMatchesFolder_ShouldNotApply_WhenFileDeclaresNoNamespace() =>
        Assert.Empty(await RunAsync(new NamespaceFolderAnalyzer(), "[assembly: System.CLSCompliant(false)]", path: UnitPath));

    [Fact]
    public async Task LayerMarker_ShouldRequireIntegrationTrait_OnIntegrationTestClasses()
    {
        const string Source = """
            using Xunit;

            [Trait("Category", "Integration")]
            public class MarkedTests { [Fact] public void A_ShouldDoIt() { } }

            public class UnmarkedTests
            {
                [Trait("Category", "Integration")]
                [Fact] public void A_ShouldDoIt() { }
            }

            public class NotATestClass { public void Helper() { } }
            """;

        var analyzer = new LayerMarkerAnalyzer();
        foreach (var path in new[] { IntegrationPath, BrowserPath, PlatformRealEnvironmentPath })
        {
            var diagnostic = Assert.Single(await RunAsync(analyzer, Source, path: path));
            Assert.Equal("UnmarkedTests: missing [Trait(\"Category\", \"Integration\")]", Reason(diagnostic));
        }
    }

    /// <summary>The browser layer runs every time (same mark as integration). Explicit is not required.</summary>
    [Fact]
    public async Task LayerMarker_ShouldNotRequireExplicit_OnBrowserTests()
    {
        const string Source = """
            using Xunit;

            [Trait("Category", "Integration")]
            public class SampleTests
            {
                [Fact] public void A_ShouldDoIt() { }
                [Fact(Explicit = true)] public void B_ShouldDoIt() { }
            }
            """;

        Assert.Empty(await RunAsync(new LayerMarkerAnalyzer(), Source, path: BrowserPath));
    }

    [Fact]
    public async Task LayerMarker_ShouldRequireExplicit_OnRealEnvironmentTests()
    {
        const string Source = """
            using Xunit;

            [Trait("Category", "Integration")]
            public class SampleTests
            {
                [Fact(Explicit = true)] public void A_ShouldDoIt() { }
                [Theory(Explicit = true), InlineData(1)] public void B_ShouldDoIt(int x) { }
                [Fact] public void C_ShouldDoIt() { }
                [Fact(Explicit = false)] public void D_ShouldDoIt() { }
            }
            """;

        Assert.Equal(
            ["C_ShouldDoIt: missing Explicit = true", "D_ShouldDoIt: missing Explicit = true"],
            (await RunAsync(new LayerMarkerAnalyzer(), Source, path: RealEnvironmentPath)).Select(Reason));
    }

    [Fact]
    public async Task LayerMarker_ShouldForbidIntegrationTrait_OnUnitAndGovernanceTests()
    {
        const string Source = """
            using Xunit;

            [Trait("Category", "Slow")]
            public class AllowedTests { [Fact] public void A_ShouldDoIt() { } }

            [Trait("Category", "Integration")]
            public class BannedTests
            {
                [Fact, Trait("Category", "Integration")] public void A_ShouldDoIt() { }
            }
            """;

        var analyzer = new LayerMarkerAnalyzer();
        foreach (var path in new[] { UnitPath, GovernancePath })
        {
            var diagnostics = await RunAsync(analyzer, Source, path: path);
            Assert.Equal(2, diagnostics.Count);
            Assert.All(diagnostics, diagnostic => Assert.EndsWith("does not belong in this layer", Reason(diagnostic)));
        }
    }

    [Fact]
    public async Task NamespaceLiteral_ShouldDetect_LiteralAndInterpolatedPrefix_InGovernanceTests()
    {
        const string Source = """
            public class Sample
            {
                private static readonly string Root = typeof(Sample).Namespace!;
                private const string Mention = "see RealtimeDebugger.UI";
                private static string Of(string name) => $"{Root}.{name}";

                private const string Ui = "RealtimeDebugger.UI";
                private static string Banned(string name) => $"RealtimeDebugger.{name}";
            }
            """;

        var analyzer = new NamespaceLiteralAnalyzer();
        var diagnostics = await RunAsync(analyzer, Source, path: GovernancePath);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.StartsWith("Namespace string: ", Reason(diagnostic)));
        // Not applied outside governance tests (unit)
        Assert.Empty(await RunAsync(analyzer, Source, path: UnitPath));
    }

    [Fact]
    public async Task LayerReference_ShouldForbidHarness_InPlatformUnitLayer()
    {
        const string Source = """
            using RealtimeDebugger.Tests.Harness;

            public class SampleTests
            {
                public string A() => TestTimeouts.Name;
                public string B() => RealtimeDebugger.Tests.Harness.TestTimeouts.Name;
                private const string Mention = "RealtimeDebugger.Tests.Harness";
            }

            namespace RealtimeDebugger.Tests.Harness
            {
                public static class TestTimeouts { public const string Name = "timeouts"; }
            }
            """;

        var analyzer = new LayerReferenceAnalyzer();
        // Harness of the using, TestTimeouts by type name only, and the fully qualified Harness and TestTimeouts (the namespace declaration and strings are not counted)
        var reasons = (await RunAsync(analyzer, Source, path: PlatformUnitPath)).Select(Reason).ToList();
        Assert.Equal(4, reasons.Count);
        Assert.All(reasons, reason => Assert.Contains(".Harness: ", reason));
        // The real environment layer uses Harness
        Assert.Empty(await RunAsync(analyzer, Source, path: PlatformRealEnvironmentPath));
    }

    [Fact]
    public async Task RenderWaitEntrance_ShouldForbidCalls_InIntegration_AndRequireTimeout_InUnit()
    {
        const string Source = """
            using Bunit;

            public class SampleTests
            {
                public void A(IRenderedComponent<object> cut)
                {
                    cut.WaitForAssertion(() => { }, System.TimeSpan.FromSeconds(1));
                    cut.WaitForAssertion(() => { });
                    cut.WaitForElements("tr", 3);
                }
            }

            namespace Bunit
            {
                public interface IRenderedComponent<T> { }

                public static class RenderedComponentWaitForHelperExtensions
                {
                    public static void WaitForAssertion<T>(this IRenderedComponent<T> cut, System.Action assertion, System.TimeSpan? timeout = null) { }
                    public static void WaitForElements<T>(this IRenderedComponent<T> cut, string cssSelector, int matchElementCount) { }
                }
            }
            """;

        var analyzer = new RenderWaitEntranceAnalyzer();
        Assert.Equal(
            ["Render wait outside the entrance: WaitForAssertion", "Render wait outside the entrance: WaitForAssertion", "Render wait outside the entrance: WaitForElements"],
            (await RunAsync(analyzer, Source, path: IntegrationPath)).Select(Reason));
        Assert.Equal(
            ["Render wait without a limit argument: WaitForAssertion", "Render wait without a limit argument: WaitForElements"],
            (await RunAsync(analyzer, Source, path: UnitPath)).Select(Reason));
    }
}

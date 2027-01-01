using RealtimeDebugger.Tests.Fixtures.Transformation;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.Transformation.Support;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Compares the plan of the whole corpus with fixed expected values (<c>Expected/Samples.{Debug,Release}.plan.txt</c>).
/// The expected values are the specification: which points become statements, and what is visible at each statement. If a compiler version changes generated names or how points appear, this turns red and it is noticed.
/// </summary>
public sealed class InstrumentationPlannerCorpusTests
{
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldMatchExpectedPlan(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Samples.cs"] = IlEngineHarness.ReadCorpus("Samples.cs") }, optimization);

        var actual = PlanText.Render(IlEngineHarness.Plan(corpus), corpus);

        ExpectedFile.AssertMatches(
            ExpectedFile.PathOf("Transformation", "IlEngine", "Expected", $"Samples.{optimization}.plan.txt"),
            actual);
    }
}

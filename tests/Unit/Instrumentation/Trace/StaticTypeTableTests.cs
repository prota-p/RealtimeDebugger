using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Protocol.InstrumentationMap;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>The static type table: number → type is received from the instrumented code itself, not searched for by name.</summary>
public sealed class StaticTypeTableTests
{
    private static readonly List<string> Names = ["System.Single, netstandard", "Game.Enemy, Assembly-CSharp"];

    [Fact]
    public void Bind_ShouldTakeTypeFromTheCode_AndAskOncePerId()
    {
        var calls = new List<int>();
        var table = new StaticTypeTable(Names, id => { calls.Add(id); return typeof(float); });

        var first = table.Bind(InstrumentationMapFactory.Local("elapsed", 0));
        var second = table.Bind(InstrumentationMapFactory.Local("remaining", 0));

        Assert.Equal(typeof(float), first.StaticType);
        Assert.Equal(typeof(float), second.StaticType);
        Assert.Equal([0], calls);
    }

    [Fact]
    public void Bind_ShouldReportUnresolvedWithTypeName_WhenTheCodeThrows()
    {
        // If the assembly of a type is missing at run time, the method that returns the type for a number throws. Only that number cannot be resolved
        var calls = 0;
        var table = new StaticTypeTable(Names, id =>
        {
            calls++;
            return id == 1 ? throw new FileNotFoundException("Could not load file or assembly 'Assembly-CSharp'.") : typeof(float);
        });

        var enemy = table.Bind(InstrumentationMapFactory.Local("target", 1));
        table.Bind(InstrumentationMapFactory.Local("target", 1));
        var elapsed = table.Bind(InstrumentationMapFactory.Local("elapsed", 0));

        Assert.Null(enemy.StaticType);
        Assert.Contains("'Game.Enemy, Assembly-CSharp'", enemy.UnresolvedReason, StringComparison.Ordinal);
        Assert.Contains("FileNotFoundException", enemy.UnresolvedReason, StringComparison.Ordinal);
        Assert.Equal(typeof(float), elapsed.StaticType);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(null, "no static type")]
    [InlineData(2, "out of range")]
    public void Bind_ShouldReportUnresolved_WhenTheIdDoesNotPointToTheTable(int? staticTypeId, string reason)
    {
        var table = new StaticTypeTable(Names, _ => throw new InvalidOperationException("must not be asked"));

        var variable = table.Bind(InstrumentationMapFactory.Local("value", staticTypeId));

        Assert.Null(variable.StaticType);
        Assert.Contains(reason, variable.UnresolvedReason, StringComparison.Ordinal);
    }

    [Fact]
    public void WatchExpression_ShouldCompile_WhenTheTypeNameCannotBeFoundByName()
    {
        // In IL2CPP the assembly of the Map's type names (the facade netstandard) is missing. The type is received by number, so the name resolver is not used
        var map = InstrumentationMapFactory.Map(
            statements: [InstrumentationMapFactory.Statement(locals: [InstrumentationMapFactory.Local("elapsed", 0)])],
            staticTypes: ["System.Single, NoSuchFacade"]);
        var projectState = new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), id => id == 0 ? typeof(float) : null);
        var compiler = new TraceValueExpressionCompiler(new NothingByName());

        var results = projectState.ApplyWatchExpressionSnapshot([new WatchExpressionRequest(0, "elapsed")], compiler, new TraceValueInspectionService(new NothingByName()));

        Assert.True(Assert.Single(results).IsAccepted);
    }

    [Fact]
    public void WatchExpression_ShouldRejectAsTypeUnresolved_WhenTheCodeCannotLoadTheType()
    {
        var map = InstrumentationMapFactory.Map(
            statements: [InstrumentationMapFactory.Statement(locals: [InstrumentationMapFactory.Local("target", 0)])],
            staticTypes: ["Game.Enemy, Assembly-CSharp"]);
        var projectState = new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => throw new TypeLoadException("Enemy"));
        var compiler = new TraceValueExpressionCompiler(new NothingByName());

        var result = Assert.Single(projectState.ApplyWatchExpressionSnapshot([new WatchExpressionRequest(0, "target")], compiler, new TraceValueInspectionService(new NothingByName())));

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, result.Status);
        Assert.Contains("Game.Enemy", result.ErrorSummary, StringComparison.Ordinal);
    }

    /// <summary>A resolver that can look up nothing by name (for type names written in expressions; confirms that it is not used for static types).</summary>
    private sealed class NothingByName : IClrTypeNameResolver
    {
        public Type? Resolve(string clrTypeName) => null;

        public Type? ResolveQualified(IReadOnlyList<string> names, IReadOnlyList<int> arities, out bool ambiguous)
        {
            ambiguous = false;
            return null;
        }
    }
}

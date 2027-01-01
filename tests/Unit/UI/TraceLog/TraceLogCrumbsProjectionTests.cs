using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Projection of the filter breadcrumbs: the Focus → the levels of the place, and the filter cut at a level.</summary>
public sealed class TraceLogCrumbsProjectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Even when the Focus points to a statement (the Focus has no method), the level of the statement's method is shown, and the method level can filter.</summary>
    [Fact]
    public void Places_ShouldIncludeTheMethodOfTheFocusedStatement()
    {
        var run = Run();
        var focus = new FocusState(NullLogger<FocusState>.Instance);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SelectStatement(2);

        var places = TraceLogCrumbsProjection.Places(run, focus, line => $"L{line}");

        Assert.Null(focus.MethodIndex);
        Assert.Equal(
            [TraceLogPlaceDepth.Project, TraceLogPlaceDepth.File, TraceLogPlaceDepth.Method, TraceLogPlaceDepth.Statement],
            places.Select(place => place.Depth));
        Assert.Equal(["App", "Worker.cs", "M1", "L12"], places.Select(place => place.Text));

        var byMethod = TraceLogCrumbsProjection.Filter(run, focus, TraceLogPlaceDepth.Method, set: null);
        Assert.Equal((0, 1, null), (byMethod.FileIndex, byMethod.MethodIndex, byMethod.StatementId));
        var byStatement = TraceLogCrumbsProjection.Filter(run, focus, TraceLogPlaceDepth.Statement, set: null);
        Assert.Equal((0, 1, 2), (byStatement.FileIndex, byStatement.MethodIndex, byStatement.StatementId));
    }

    /// <summary>When the Focus points to a method, the levels go down to that method (no statement level). The filter depth is rounded to the levels the Focus has.</summary>
    [Fact]
    public void Places_ShouldEndAtTheFocusedMethod_AndEffectiveDepthShouldNotExceedIt()
    {
        var run = Run();
        var focus = new FocusState(NullLogger<FocusState>.Instance);
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 0);

        var places = TraceLogCrumbsProjection.Places(run, focus, line => $"L{line}");

        Assert.Equal([TraceLogPlaceDepth.Project, TraceLogPlaceDepth.File, TraceLogPlaceDepth.Method], places.Select(place => place.Depth));
        Assert.Equal(TraceLogPlaceDepth.Method, TraceLogCrumbsProjection.Effective(TraceLogPlaceDepth.Statement, places));
        Assert.Equal(TraceLogPlaceDepth.File, TraceLogCrumbsProjection.Effective(TraceLogPlaceDepth.File, places));
        Assert.Equal(TraceLogPlaceDepth.All, TraceLogCrumbsProjection.Effective(TraceLogPlaceDepth.Statement, []));
    }

    /// <summary>A run with a project of 1 file (Worker.cs) and 2 methods (M0: #0 / M1: #1, #2).</summary>
    private static RunState Run()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0", statementId: 0), InstrumentationMapFactory.Method("M1", statementId: 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 10),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 12),
            ]);
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        return run;
    }
}

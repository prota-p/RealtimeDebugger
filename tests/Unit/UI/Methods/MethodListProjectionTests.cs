using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Methods;

/// <summary>The rules of the method list of the focused file. The order is Map order, and the heat is the rollup of the statements under the method.</summary>
public sealed class MethodListProjectionTests
{
    [Fact]
    public void Build_ShouldListMethodsInMapOrder_WithRolledUpHeat()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("Run"), InstrumentationMapFactory.Method("Step", statementId: 2)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 2),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 5),
            ]);
        var project = new RunProjectState(Guid.NewGuid(), "App", map, ProjectSourceSnapshot.Unknown);
        project.RecordStatementHit(0, 100);
        project.RecordStatementHit(2, 91);

        var rows = MethodListProjection.Build(project, currentTickSeq: 100, fileIndex: 0, selectedMethodIndex: 1);

        Assert.Equal(["Run", "Step"], rows.Select(row => row.Name));
        Assert.Equal([0, 1], rows.Select(row => row.MethodIndex));
        Assert.Equal(new HeatSummary(10, 1, 2), rows[0].Heat);
        Assert.Equal(new HeatSummary(1, 1, 1), rows[1].Heat);
        Assert.Equal([false, true], rows.Select(row => row.IsSelected));
    }

    /// <summary>The number in the held mark is the total of the threads held at the statements under the method (infinite and finite separately).</summary>
    [Fact]
    public void Build_ShouldCountHeldThreads_PerMethod()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("Run"), InstrumentationMapFactory.Method("Step", statementId: 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 5),
            ]);
        var project = new RunProjectState(Guid.NewGuid(), "App", map, ProjectSourceSnapshot.Unknown);
        project.ApplyHeld(new Dictionary<int, HeldStatement>
        {
            [1] = new(
                1,
                [
                    new HeldThread(7, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 1),
                    new HeldThread(8, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 2),
                    new HeldThread(9, 0, DateTimeOffset.UnixEpoch, LimitMs: 500, StartSeq: 3),
                ],
                DateTimeOffset.UnixEpoch),
        });

        var rows = MethodListProjection.Build(project, currentTickSeq: 100, fileIndex: 0, selectedMethodIndex: null);

        Assert.Equal([HeldCount.None, new HeldCount(2, 1)], rows.Select(row => row.Held));
    }

    /// <summary>Rows show the shortened form, and the fully qualified name is kept for the hover (MethodDisplayNameTests covers the shortening rule itself).</summary>
    [Fact]
    public void Build_ShouldShowShortenedName_AndKeepFullNameForHover()
    {
        var rows = BuildRowsFor(
            "BlueEnemyTank.cs",
            "UnityDebuggee.BlueEnemyTank.TakeHit(Shell)",
            "UnityDebuggee.BlueEnemyTank.FindIncomingShell()");

        Assert.Equal(["TakeHit(Shell)", "FindIncomingShell()"], rows.Select(row => row.Name));
        Assert.Equal(
            ["UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", "UnityDebuggee.BlueEnemyTank.FindIncomingShell()"],
            rows.Select(row => row.FullName));
    }

    private static IReadOnlyList<MethodRow> BuildRowsFor(string fileName, params string[] methodNames)
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File(fileName, [.. methodNames.Select((name, index) => InstrumentationMapFactory.Method(name, statementId: index))])],
            statements: [.. methodNames.Select((_, index) => InstrumentationMapFactory.Statement(fileId: 0, methodId: index, startLine: index + 1))]);
        var project = new RunProjectState(Guid.NewGuid(), "App", map, ProjectSourceSnapshot.Unknown);

        return MethodListProjection.Build(project, currentTickSeq: 100, fileIndex: 0, selectedMethodIndex: null);
    }

    [Fact]
    public void Build_ShouldReturnEmpty_ForFileIndexOutsideMap()
    {
        var project = new RunProjectState(Guid.NewGuid(), "App", InstrumentationMapFactory.Map(), ProjectSourceSnapshot.Unknown);

        Assert.Empty(MethodListProjection.Build(project, 100, fileIndex: 3, selectedMethodIndex: null));
    }
}

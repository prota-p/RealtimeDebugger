using RealtimeDebugger.Tests.Fixtures.Protocol;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>Carrying over the Focus when switching the read source (live ⇔ opened Recording), and how the tick of a seek is fitted into the range (pure functions).</summary>
public sealed class FocusCarryOverTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // No runs in live (all runs at the destination are treated as ended).
    private static readonly IReadOnlyList<RunState> NoLiveRuns = [];

    /// <summary>If the same run id exists at the destination, stays on that run. The place is handed back without being rewritten.</summary>
    [Fact]
    public void Carry_ShouldKeepPlace_WhenSameRunAndBuildExist()
    {
        var focus = Focus();
        focus.SelectMethod(RunId, BuildId, fileIndex: 1, methodIndex: 2);
        focus.SelectStatement(9);
        var target = Runs(Run(RunId, BuildId));

        Assert.Equal(new FocusPlace(RunId, BuildId, 1, 2, 9), FocusCarryOver.Carry(target, NoLiveRuns, focus));
    }

    /// <summary>
    /// Decides only the run at the destination: the same run id if it exists, otherwise <c>RunFollowPolicy.Default</c>, and no run if there is nothing.
    /// The place is not rewritten even if the destination does not have the build (the Focus Place Policy resolves it in the run at the destination).
    /// </summary>
    [Fact]
    public void Carry_ShouldChooseOnlyTheRun_AndKeepThePlace_EvenWhenTheBuildIsNotThere()
    {
        var focus = Focus();
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        var otherBuild = Guid.NewGuid();
        var otherRun = Guid.NewGuid();

        Assert.Equal(new FocusPlace(RunId, BuildId, 1, null, null), FocusCarryOver.Carry(Runs(Run(RunId, otherBuild)), NoLiveRuns, focus));
        Assert.Equal(new FocusPlace(otherRun, BuildId, 1, null, null), FocusCarryOver.Carry(Runs(Run(otherRun, BuildId)), NoLiveRuns, focus));
        Assert.Equal(new FocusPlace(null, BuildId, 1, null, null), FocusCarryOver.Carry(EmptyObservationRuns.Instance, NoLiveRuns, focus));
    }

    /// <summary>If the same run id is not at the destination, the first run that is running in live. If none is running, the last run in the order (not the first).</summary>
    [Fact]
    public void Carry_ShouldUseTheDefaultRun_WhenTheSameRunIsNotThere()
    {
        var focus = Focus();
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        var (first, second, third) = (Run(Guid.NewGuid(), BuildId), Run(Guid.NewGuid(), BuildId), Run(Guid.NewGuid(), BuildId));
        var target = Runs(first, second, third);
        var liveSecond = new RunState(second.RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));

        Assert.Equal(second.RunId, FocusCarryOver.Carry(target, [liveSecond], focus).RunId);
        Assert.Equal(third.RunId, FocusCarryOver.Carry(target, NoLiveRuns, focus).RunId);
    }

    /// <summary>Unspecified (null) is the end of the record, and outside the range is moved to the edge.</summary>
    [Fact]
    public void Clamp_ShouldDefaultToEnd_AndStayInsideRange()
    {
        Assert.Equal(300UL, SeekPolicy.Clamp(null, 100, 300));
        Assert.Equal(100UL, SeekPolicy.Clamp(5, 100, 300));
        Assert.Equal(300UL, SeekPolicy.Clamp(999, 100, 300));
        Assert.Equal(150UL, SeekPolicy.Clamp(150, 100, 300));
    }

    /// <summary>
    /// The node of the Focus is carried over only when the destination is the same run (node numbers are the same within the same run). Not carried over if the run changes.
    /// Even if the destination does not have the build, it is carried over for the same run (the place is waiting; the Focus Node Policy checks whether the node is in the window).
    /// </summary>
    [Fact]
    public void CarryNode_ShouldCarryTheNode_OnlyWhenTheRunIsTheSame()
    {
        var focus = Focus();
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 1, methodIndex: 2, statementId: null, nodeId: 5);

        Assert.Equal(5L, FocusCarryOver.CarryNode(FocusCarryOver.Carry(Runs(Run(RunId, BuildId)), NoLiveRuns, focus), focus));
        Assert.Equal(5L, FocusCarryOver.CarryNode(FocusCarryOver.Carry(Runs(Run(RunId, Guid.NewGuid())), NoLiveRuns, focus), focus));
        Assert.Null(FocusCarryOver.CarryNode(FocusCarryOver.Carry(Runs(Run(Guid.NewGuid(), BuildId)), NoLiveRuns, focus), focus));
        Assert.Null(FocusCarryOver.CarryNode(FocusPlace.None, focus));
    }

    /// <summary>The hit of the Focus is carried over only when the destination is the same run (when the tick can be carried over) (hits of the same run have the same numbers).</summary>
    [Fact]
    public void CarryHit_ShouldCarryTheHit_OnlyWithTheRunAndTheTick()
    {
        var focus = Focus();
        focus.SelectHit(RunId, BuildId, fileIndex: 1, statementId: 9, tickSeq: 140, hitSeq: 3);

        var place = FocusCarryOver.Carry(Runs(Run(RunId, BuildId)), NoLiveRuns, focus);
        Assert.Equal((140UL, 3UL), (FocusCarryOver.CarryTick(place, focus)!.Value, FocusCarryOver.CarryHit(place, focus)!.Value));

        // For the same run, carries over the tick and the hit even if the destination does not have the build (the place is waiting).
        var sameRun = FocusCarryOver.Carry(Runs(Run(RunId, Guid.NewGuid())), NoLiveRuns, focus);
        Assert.Equal(140UL, FocusCarryOver.CarryTick(sameRun, focus));
        Assert.Equal(3UL, FocusCarryOver.CarryHit(sameRun, focus));
        Assert.Null(FocusCarryOver.CarryHit(FocusCarryOver.Carry(Runs(Run(Guid.NewGuid(), BuildId)), NoLiveRuns, focus), focus));
        Assert.Null(FocusCarryOver.CarryNode(place, focus));
    }

    private static FocusState Focus() => new(NullLogger<FocusState>.Instance);

    private static RunState Run(Guid runId, Guid buildId)
    {
        var run = new RunState(runId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(buildId, () => new RunProjectState(
            buildId, "App", InstrumentationMapFactory.Map(buildId: buildId, files: [InstrumentationMapFactory.File("A.cs"), InstrumentationMapFactory.File("B.cs")]), ProjectSourceSnapshot.Unknown));
        return run;
    }

    private static OpenedRecordingState Runs(params RunState[] runs) =>
        new(new RecordingSummary("rec", DateTimeOffset.UnixEpoch, null, []), runs, new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), new StubRecordingHistorySource());
}

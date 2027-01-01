using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>The view interpretation of "the same logical process": the follow key, the judgment of the successor, when to switch (the way of resolving the place is in <c>FocusPlacePolicyTests</c>).</summary>
public sealed class RunFollowPolicyTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    /// <summary>The label first; if absent, the entry assembly + machine name (ui/overview.md「システム起因の関心遷移」).</summary>
    [Fact]
    public void KeyOf_ShouldPreferUserLabel()
    {
        Assert.Equal("api", RunFollowPolicy.KeyOf(Run(label: "api")));
        Assert.Equal("App@DEV-01", RunFollowPolicy.KeyOf(Run(label: string.Empty)));
    }

    /// <summary>The successor is a run with "the same key, alive, started at or after the ended run". Switches only when there is exactly one.</summary>
    [Fact]
    public void FindSuccessor_ShouldReturnTheOnlyMatchingNewerRun()
    {
        var old = Run(startedAt: T0);
        old.MarkTerminated();
        var successor = Run(startedAt: T0.AddSeconds(5));
        var unrelated = Run(startedAt: T0.AddSeconds(5), assembly: "Other");

        Assert.Same(successor, RunFollowPolicy.FindSuccessor([old, successor, unrelated], old));
    }

    [Fact]
    public void FindSuccessor_ShouldReturnNull_WhenAmbiguousOrAbsent()
    {
        var old = Run(startedAt: T0);
        old.MarkTerminated();

        Assert.Null(RunFollowPolicy.FindSuccessor([old], old));
        Assert.Null(RunFollowPolicy.FindSuccessor([old, Run(startedAt: T0.AddSeconds(1)), Run(startedAt: T0.AddSeconds(2))], old));
        Assert.Equal(2, RunFollowPolicy.Successors([old, Run(startedAt: T0.AddSeconds(1)), Run(startedAt: T0.AddSeconds(2))], old).Count);
    }

    /// <summary>A run that started before the ended run (the older one that was running in parallel) is not a successor.</summary>
    [Fact]
    public void FindSuccessor_ShouldIgnoreRunsStartedBeforeTheTerminatedOne()
    {
        var old = Run(startedAt: T0.AddSeconds(10));
        old.MarkTerminated();

        Assert.Null(RunFollowPolicy.FindSuccessor([Run(startedAt: T0), old], old));
    }

    /// <summary>The run chosen when the Focus has no run: the first in order among the running runs.</summary>
    [Fact]
    public void Default_ShouldChooseTheFirstRunningRun()
    {
        var ended = Run(startedAt: T0);
        ended.MarkTerminated();
        var (first, second) = (Run(startedAt: T0.AddSeconds(1)), Run(startedAt: T0.AddSeconds(2)));
        RunState[] runs = [ended, first, second];

        Assert.Same(first, RunFollowPolicy.Default(runs, runs));
    }

    /// <summary>If no run is running, the last in order (the run that ended last). If there are no runs, chooses none.</summary>
    [Fact]
    public void Default_ShouldChooseTheLastRun_WhenNoneIsRunning_AndNothing_WhenEmpty()
    {
        var (older, newer) = (Run(startedAt: T0), Run(startedAt: T0.AddSeconds(1)));
        older.MarkTerminated();
        newer.MarkTerminated();
        RunState[] runs = [older, newer];

        Assert.Same(newer, RunFollowPolicy.Default(runs, runs));
        Assert.Null(RunFollowPolicy.Default([], runs));
    }

    /// <summary>Whether a run of a Recording (only the record has ended) is alive is decided by the live run with the same run id. If it is not in live, it has ended.</summary>
    [Fact]
    public void Default_ShouldTakeLivenessFromLiveRuns()
    {
        var live = Run(startedAt: T0.AddSeconds(1));
        var recordedGone = Run(startedAt: T0);
        recordedGone.MarkTerminated();
        var recordedAlive = new RunState(live.RunId, new RunSummary(1, "App.exe", "DEV-01", "App", string.Empty, T0.AddSeconds(1)));
        recordedAlive.MarkTerminated();

        Assert.Same(recordedAlive, RunFollowPolicy.Default([recordedGone, recordedAlive], [live]));
        Assert.Same(recordedAlive, RunFollowPolicy.Default([recordedGone, recordedAlive], []));
        Assert.Same(recordedGone, RunFollowPolicy.Default([recordedAlive, recordedGone], []));
    }

    private static RunState Run(string label = "", string assembly = "App", DateTimeOffset? startedAt = null) =>
        new(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", assembly, label, startedAt ?? T0));

    private static RunProjectState Project(Guid buildId, string stableKey, params string[] files) =>
        new(
            buildId,
            "App",
            InstrumentationMapFactory.Map(buildId: buildId, projectStableKey: stableKey, files: [.. files.Select(f => InstrumentationMapFactory.File(f))]),
            ProjectSourceSnapshot.Unknown);
}

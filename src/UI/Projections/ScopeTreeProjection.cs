using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The node kind of the Explorer tree.</summary>
public enum ScopeNodeKind
{
    Run,
    Project,
    File,
}

/// <summary>The identity of a node (used to match expansion state and selection). FileIndex = -1 except for File; BuildId = Guid.Empty for Run.</summary>
public readonly record struct ScopeNodeKey(ScopeNodeKind Kind, Guid RunId, Guid BuildId, int FileIndex)
{
    public static ScopeNodeKey Run(Guid runId) => new(ScopeNodeKind.Run, runId, Guid.Empty, -1);

    public static ScopeNodeKey Project(Guid runId, Guid buildId) => new(ScopeNodeKind.Project, runId, buildId, -1);

    public static ScopeNodeKey File(Guid runId, Guid buildId, int fileIndex) => new(ScopeNodeKind.File, runId, buildId, fileIndex);
}

/// <summary>The skeleton of the tree (the order and expansion state of project / file) and the run rows. Does not change with ticks. HasChildren / IsExpanded of a run row are the opening and closing of the run list.</summary>
public sealed record ScopeNode(ScopeNodeKey Key, int Depth, string Label, bool HasChildren, bool IsExpanded);

/// <summary>The display content of one Explorer row = the skeleton + the heat and selection at that moment.</summary>
/// <remarks>
/// IsRunning is whether the live run with the same run id is alive. Held is the number of threads held under the node (infinite and finite separately. Traceable even when collapsed). IsProjectKeyMissing is the state where the project has no `ProjectStableKey` and cannot be named from the configuration (project rows only). IsUnreadable is a project whose snapshot could not be made (the Recording does not include the Map).
/// HasRecordGap (the record has a loss), IsFocused (the run of the Focus), SuccessorCandidates (the run of the Focus has ended and has 0, or 2 or more, successors. LIVE only), and DisplayLag (the lag of the screen's copy) are for run rows only.
/// </remarks>
public sealed record ScopeRow(
    ScopeNode Node,
    HeatSummary Heat,
    bool IsRunning,
    bool IsSelected,
    HeldCount Held = default,
    int UnboundCount = 0,
    bool IsProjectKeyMissing = false,
    bool IsUnreadable = false,
    bool HasRecordGap = false,
    bool IsFocused = false,
    int? SuccessorCandidates = null,
    RunDisplayLag DisplayLag = RunDisplayLag.None);

/// <summary>The run rows of the Explorer: the heading (the run of the Focus), and the other runs when open (in the order of the read source).</summary>
internal sealed record ExplorerRuns(ScopeRow? Focused, IReadOnlyList<ScopeRow> Others)
{
    public static readonly ExplorerRuns None = new(null, []);
}

/// <summary>The mapping from the Observation State Store → the Explorer (the run of the heading, and the project › file tree of that run).</summary>
/// <remarks>
/// <para>
/// Separates the skeleton (<see cref="BuildStructure"/>) from the rows (<see cref="BuildRow"/>). The skeleton changes only with the addition or removal of runs / projects and the expansion state,
/// while the heat of the rows changes every tick. To draw only the visible rows (<c>VirtualizedList</c>), rows are made from the skeleton when requested.
/// </para>
/// <para>
/// Files are shown in the order of the Instrumentation Map (= the file index at build time). Never reordered by hits
/// (because if the order moved every tick, the row the user is following would run away). The heat of a collapsed node is the rollup of everything under it
/// (traceable even when collapsed is the same requirement as for the held badge).
/// </para>
/// </remarks>
internal static class ScopeTreeProjection
{
    /// <summary>The project › file skeleton of the run of the Focus. Nothing under a node in <paramref name="collapsed"/> is shown (all expanded by default). Empty if the Focus has no run.</summary>
    /// <remarks>
    /// Projects whose snapshot could not be made (<see cref="IObservationRuns.UnreadableProjectsOf"/>) are also shown in the same order, as nodes without children.
    /// The pane only passes the Read Port and does not know which mode it is drawing.
    /// </remarks>
    public static IReadOnlyList<ScopeNode> BuildStructure(IObservationRuns runs, Guid? focusedRunId, IReadOnlySet<ScopeNodeKey> collapsed)
    {
        var nodes = new List<ScopeNode>();
        if (focusedRunId is not { } runId || runs.FindRun(runId) is not { } run)
        {
            return nodes;
        }

        var projects = run.Projects
            .Select(project => (project.ProjectName, project.BuildId, State: (RunProjectState?)project))
            .Concat(runs.UnreadableProjectsOf(run.RunId).Select(summary => (summary.ProjectName, summary.BuildId, State: (RunProjectState?)null)))
            .OrderBy(project => project.ProjectName, StringComparer.Ordinal)
            .ToList();

        foreach (var (projectName, buildId, state) in projects)
        {
            // An unreadable project has no Map, so it has no files (no children). BuildRow derives the row's mark from the absence of the snapshot.
            var fileMappings = state?.InstrumentationMap.FileMappings;
            var projectKey = ScopeNodeKey.Project(run.RunId, buildId);
            var projectExpanded = !collapsed.Contains(projectKey);
            // One level below the run heading, so that the project reads as a part of the run.
            nodes.Add(new ScopeNode(projectKey, Depth: 1, projectName, HasChildren: fileMappings is { Count: > 0 }, projectExpanded));
            if (fileMappings is null || !projectExpanded)
            {
                continue;
            }

            for (var fileIndex = 0; fileIndex < fileMappings.Count; fileIndex++)
            {
                nodes.Add(new ScopeNode(
                    ScopeNodeKey.File(run.RunId, buildId, fileIndex),
                    Depth: 2,
                    fileMappings[fileIndex].FileRelativePath,
                    HasChildren: false,
                    IsExpanded: false));
            }
        }

        return nodes;
    }

    /// <summary>
    /// The heading (the run of the Focus), and the rows of the other runs when the list is open (one level below the heading). The heading has the open/close arrow only when there are two or more runs.
    /// There is no heading if the run of the Focus is not in the read source.
    /// </summary>
    /// <param name="runs">The runs of the read source (the order of the Read Port).</param>
    /// <param name="liveRuns">The live runs (where to look up whether a run is alive. The same as <paramref name="runs"/> in LIVE).</param>
    public static ExplorerRuns BuildRuns(IReadOnlyList<RunState> runs, IReadOnlyList<RunState> liveRuns, Guid? focusedRunId, FocusMode mode, bool isListOpen)
    {
        var focused = focusedRunId is { } runId ? runs.FirstOrDefault(run => run.RunId == runId) : null;
        if (focused is null)
        {
            return ExplorerRuns.None;
        }

        var canOpen = runs.Count > 1;
        var open = canOpen && isListOpen;
        var header = BuildRunRow(focused, runs, liveRuns, focused.RunId, mode, depth: 0, canOpen, open);
        var others = open
            ? runs.Where(run => run.RunId != focused.RunId).Select(run => BuildRunRow(run, runs, liveRuns, focused.RunId, mode, depth: 1, hasChildren: false, isExpanded: false)).ToList()
            : [];
        return new ExplorerRuns(header, others);
    }

    /// <summary>One run row. Whether it is alive is decided not by the run being drawn but by the live run with the same run id (for a run of a Recording, only the record has ended).</summary>
    private static ScopeRow BuildRunRow(RunState run, IReadOnlyList<RunState> runs, IReadOnlyList<RunState> liveRuns, Guid focusedRunId, FocusMode mode, int depth, bool hasChildren, bool isExpanded)
    {
        var node = new ScopeNode(ScopeNodeKey.Run(run.RunId), depth, run.DisplayName, hasChildren, isExpanded);
        var isRunning = RunFollowPolicy.IsRunningLive(liveRuns, run.RunId);
        var isFocused = run.RunId == focusedRunId;

        // Successor candidates concern run following, so LIVE only. With 1, the Policy switches, so it gets no mark.
        int? candidates = mode == FocusMode.Live && isFocused && !isRunning ? RunFollowPolicy.Successors(runs, run).Count : null;
        return BuildRow(node, run, selectedBuildId: null, selectedFileIndex: null, isRunning) with
        {
            IsFocused = isFocused,
            SuccessorCandidates = candidates == 1 ? null : candidates,
            DisplayLag = run.DisplayLag,
        };
    }

    /// <summary>Puts the heat and selection at that moment on one node of the skeleton. <paramref name="run"/> is the run of the node (looked up by the caller).</summary>
    /// <param name="isLiveRunRunning">Whether the live run with the same run id is alive (for the ended mark. Not whether the run being drawn is alive. For a run of a Recording, only the record has ended).</param>
    public static ScopeRow BuildRow(ScopeNode node, RunState run, Guid? selectedBuildId, int? selectedFileIndex, bool isLiveRunRunning)
    {
        // Read the tick first, and only once (the reader's rule).
        var tickSeq = run.TickSeq;

        var heat = node.Key.Kind switch
        {
            ScopeNodeKind.Run => run.Projects.Aggregate(HeatSummary.Cold, (sum, project) => sum.Add(HeatRollup.OfProject(project, tickSeq))),
            ScopeNodeKind.Project => run.FindProject(node.Key.BuildId) is { } project ? HeatRollup.OfProject(project, tickSeq) : HeatSummary.Cold,
            _ => run.FindProject(node.Key.BuildId) is { } project
                ? HeatRollup.OfStatements(project, tickSeq, project.Index.StatementsOfFile(node.Key.FileIndex))
                : HeatSummary.Cold,
        };

        var heldCount = node.Key.Kind switch
        {
            ScopeNodeKind.Run => run.Projects.Aggregate(HeldCount.None, (sum, project) => sum + HeldRollup.CountInProject(project)),
            ScopeNodeKind.Project => run.FindProject(node.Key.BuildId) is { } project ? HeldRollup.CountInProject(project) : HeldCount.None,
            _ => run.FindProject(node.Key.BuildId) is { } project ? HeldRollup.CountInFile(project, node.Key.FileIndex) : HeldCount.None,
        };

        // Configuration entries that did not bind to the build point to statements not in the Map, so they cannot be shown on file rows. Show them on the project row (and as the total on the run row).
        var unboundCount = node.Key.Kind switch
        {
            ScopeNodeKind.Run => run.Projects.Sum(project => project.ObservationConfigurationStatus.Bindings.UnboundCount),
            ScopeNodeKind.Project => run.FindProject(node.Key.BuildId)?.ObservationConfigurationStatus.Bindings.UnboundCount ?? 0,
            _ => 0,
        };

        // There is one selection mark, on the project or file row of the place of the Focus (the file row if a file is selected, the project row if only down to the project).
        var isSelected = node.Key.BuildId == selectedBuildId && node.Key.Kind switch
        {
            ScopeNodeKind.File => node.Key.FileIndex == selectedFileIndex,
            ScopeNodeKind.Project => selectedFileIndex is null,
            _ => false,
        };

        // A project built without the `.rtd` marker cannot be named from the configuration (a state-type problem of the project scope. ui/problems.md「問題の表示」).
        var isProjectKeyMissing = node.Key.Kind == ScopeNodeKind.Project
            && run.FindProject(node.Key.BuildId) is { } keyed
            && string.IsNullOrEmpty(keyed.InstrumentationMap.ProjectStableKey);

        // A project row without a snapshot = the Recording does not include the Map (a state-type problem of the Recording scope. There is no material to draw, so a click does not change the Focus).
        var isUnreadable = node.Key.Kind == ScopeNodeKind.Project && run.FindProject(node.Key.BuildId) is null;

        // The entry mark for losses of the whole run (the sequence of facts). Details are in the first row of Trace Log.
        var hasRecordGap = node.Key.Kind == ScopeNodeKind.Run && run.HasRecordGap;

        return new ScopeRow(node, heat, isLiveRunRunning, isSelected, heldCount, unboundCount, isProjectKeyMissing, isUnreadable, hasRecordGap);
    }
}

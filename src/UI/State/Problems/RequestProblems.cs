namespace RealtimeDebugger.UI.State.Problems;

/// <summary>A failed request (local to the pane in ui/problems.md「問題の表示」). Rejections are stated by the notice bar of Notices, so they are not put here.</summary>
internal enum RequestProblem
{
    /// <summary>The request did not get through to the debugger (an exception).</summary>
    RequestFailed,

    /// <summary>The statement already records the same expression in the current set (not requested).</summary>
    WatchExpressionDuplicate,

    /// <summary>The expression of the value row is not in a form that may be saved to configuration (not requested; it can be added by typing it in the input).</summary>
    WatchExpressionNotSavable,
}

/// <summary>
/// Where the request was made (the pane). A failed request is attached to it, and the menu of Object Operations uses it to drop a "go" that is meaningless where the menu was opened.
/// </summary>
internal enum RequestOrigin
{
    Code,
    ObservationSets,
    Values,
    Explorer,
    Methods,
    TraceLog,

    /// <summary>The surfaces that have no notice bar of their own: the usage popover of the status bar (rows of heavy Tracepoints) and the capture list of the toolbar. The status bar states their failed requests.</summary>
    StatusBar,
}

/// <summary>
/// Holds problems local to a pane (failed requests) per pane. One per Viewpoint (circuit).
/// What was requested from a menu is attached to the pane that opened the menu, and a direct operation in a pane to that pane; it is stated in one notice bar at the top of the requesting pane.
/// As for lifetime, it is discarded "at the next request in that pane" (<see cref="Clear"/>).
/// </summary>
internal sealed class RequestProblems
{
    private readonly Dictionary<RequestOrigin, RequestProblem> _problems = [];

    /// <summary>The problem of some pane changed (redraw).</summary>
    public event Action? Changed;

    /// <summary>The current problem of this pane. null if there is none.</summary>
    public RequestProblem? Of(RequestOrigin pane) => _problems.TryGetValue(pane, out var problem) ? problem : null;

    /// <summary>A new request is made in this pane (the previous problem is discarded).</summary>
    public void Clear(RequestOrigin pane)
    {
        if (_problems.Remove(pane))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>What was requested in this pane failed.</summary>
    public void Report(RequestOrigin pane, RequestProblem problem)
    {
        if (_problems.TryGetValue(pane, out var current) && current == problem)
        {
            return;
        }

        _problems[pane] = problem;
        Changed?.Invoke();
    }
}

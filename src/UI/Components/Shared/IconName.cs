namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>The bundled icons (general icons and observation marks, all drawn in-house). When adding one, add the mapping in <see cref="IconCatalog"/> and the SVG in Icons/ together.</summary>
public enum IconName
{
    ChevronUp,
    ChevronDown,
    ChevronRight,
    Maximize,
    Restore,
    Run,
    Project,
    File,
    Method,
    Info,
    Close,
    Ellipsis,
    Add,
    Search,
    Camera,
    Statement,
    Edit,
    Note,
    Checklist,
    Eye,

    /// <summary>A Watch Expression with an extent written (records more than the summary).</summary>
    Layers,

    /// <summary>Observation mark: value recording (filled diamond).</summary>
    MarkTrace,

    /// <summary>Observation mark: value recording off (hollow diamond).</summary>
    MarkTraceOff,

    /// <summary>Observation mark: finite wait (filled round clock).</summary>
    MarkWaitFinite,

    /// <summary>Observation mark: infinite wait (filled circle with the two pause bars cut out).</summary>
    MarkWaitInfinite,

    /// <summary>Observation mark: expression (diamond in parentheses).</summary>
    MarkExpression,

    /// <summary>Observation mark: has a problem (`!`). Overlaid on the mark of the target, or put in the place of the mark (<see cref="StateOverlay"/>).</summary>
    MarkProblem,

    /// <summary>One iteration of a loop (iteration node). Goes around a square back to the head, so it is not confused with the wait marks (round).</summary>
    MarkLoop,
}

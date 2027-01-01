using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Screenshots;

/// <summary>Target that `Screenshot` captures. Three kinds: `process` (automatically resolves the window of the run's process itself) / `window` (a window that matches <see cref="WindowSelector"/>) / `desktop` (the whole monitor).</summary>
/// <remarks>Does not hold a window handle. Only the kind and the selector can be persisted and named; the realizer (debugger) resolves the window periodically.</remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed record ScreenshotTarget
{
    private ScreenshotTarget(ScreenshotTargetKind kind, int processId, WindowSelector? window)
    {
        Kind = kind;
        ProcessId = processId;
        Window = window;
    }

    public ScreenshotTargetKind Kind { get; }

    /// <summary>OS process id for <see cref="ScreenshotTargetKind.Process"/>. 0 otherwise.</summary>
    public int ProcessId { get; }

    /// <summary>Selector for <see cref="ScreenshotTargetKind.Window"/>. null otherwise.</summary>
    public WindowSelector? Window { get; }

    public static ScreenshotTarget Process(int processId)
    {
        if (processId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processId), processId, "ProcessId must be positive.");
        }

        return new ScreenshotTarget(ScreenshotTargetKind.Process, processId, null);
    }

    public static ScreenshotTarget OfWindow(WindowSelector selector)
        => new(ScreenshotTargetKind.Window, 0, selector ?? throw new ArgumentNullException(nameof(selector)));

    public static ScreenshotTarget Desktop { get; } = new(ScreenshotTargetKind.Desktop, 0, null);
}

/// <summary>Kind of <see cref="ScreenshotTarget"/>.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum ScreenshotTargetKind
{
    /// <summary>Automatically finds the window of the process that runs the project.</summary>
    Process,

    /// <summary>A window that matches the `Window Selector`.</summary>
    Window,

    /// <summary>The whole monitor.</summary>
    Desktop,
}

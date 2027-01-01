namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Address of a `Screenshot Coverage`. The intent is one per project and it is realized per run, so the key is run × project.</summary>
/// <remarks>
/// Differs from <see cref="Configuration.ObservationConfigurationBindingReport"/> in not including Build (the debugger itself realizes it,
/// and it is not tied to a build of the debuggee. configuration-persistence.md「観測設定の適用モデル」).
/// </remarks>
public readonly record struct ScreenshotCoverageKey(Guid RunId, string ProjectStableKey);

/// <summary>Current value of whether the `Screenshot` of run × project is being realized. Like `Held`, Observation holds it and the UI store copies it.</summary>
/// <remarks>
/// It is also the boundary of the range in which as-of holds (distinguishes "no change" from "was not capturing" in `Screenshot History`).
/// Binding is reported here, per run, and not in the `Binding Report`, per build (because the debugger itself realizes it and there is no round trip to the debuggee).
/// </remarks>
/// <param name="Key">run × project.</param>
/// <param name="State">Current capture state.</param>
/// <param name="TargetTitle">Title of the resolved window (empty if not resolved).</param>
/// <param name="TickSeq">Latest tick known when it became this value.</param>
/// <param name="At">Real time when it became this value (the axis for lining up across runs).</param>
public sealed record ScreenshotCoverage(ScreenshotCoverageKey Key, ScreenshotCoverageState State, string TargetTitle, ulong TickSeq, DateTimeOffset At);

/// <summary>State of a `Screenshot Coverage`.</summary>
public enum ScreenshotCoverageState
{
    /// <summary>There is no matching window (normal. The whole is not stopped).</summary>
    Unbound,

    /// <summary>Capturing. as-of holds only within this range.</summary>
    Capturing,

    /// <summary>Minimized. No frames arrive (resumes when restored).</summary>
    Minimized,

    /// <summary>An intent that is not captured. Its target conflicts with the intent of another project of the same run (one capture per run), or the target cannot be captured in this run.</summary>
    Invalid,
}

/// <summary>Notification that a `Screenshot Coverage` changed. If <paramref name="Coverage"/> is null, the address is gone (the run ended, the intent was removed).</summary>
public sealed record ScreenshotCoverageChanged(ScreenshotCoverageKey Key, ScreenshotCoverage? Coverage);

using RealtimeDebugger.Observation.Public.FocusLinks;

namespace RealtimeDebugger.UI.State.Focus;

/// <summary>Reason the pin was released in LIVE (in both cases, the pinned snapshot can no longer be rebuilt).</summary>
internal enum FocusPinReleaseReason
{
    /// <summary>The pinned tick left the window of the Flight Recorder.</summary>
    WindowPassed,

    /// <summary>The focused run ended while pinned (the window of an ended run cannot be read).</summary>
    RunEnded,
}

/// <summary>
/// The fact that the pin was released in LIVE (a one-time announcement). <paramref name="ReleasedAt"/> is the Focus at the time of release (excluding the tick);
/// once the Focus moves from there, the announcement has served its purpose (a pane compares it with the current Focus to decide whether to show it; the same form as <see cref="FocusLinkMiss"/>).
/// </summary>
internal sealed record FocusPinRelease(FocusPinReleaseReason Reason, ulong TickSeq, FocusSnapshot ReleasedAt);

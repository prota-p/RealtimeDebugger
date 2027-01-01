namespace RealtimeDebugger.UI.State.Focus;

/// <summary>The world the Focus is looking at: live observation or a preserved Recording (ui/overview.md「関心（FocusState）と連動規約」).</summary>
internal enum FocusMode
{
    /// <summary>Viewing the runs that are running now.</summary>
    Live,

    /// <summary>Viewing an Opened Recording (which Recording is <see cref="FocusState.RecordingId"/>).</summary>
    Recording,
}

namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>State overlaid on the mark of a target (the value of `data-mark-overlay`). For the rules, see coding-standards-ui.md「粒度と種類のアイコン」.</summary>
public enum StateOverlayKind
{
    /// <summary>No overlay.</summary>
    None,

    /// <summary>Has a problem (not in effect, unreadable, lost). `!` in the warning color at the bottom right of the mark.</summary>
    Problem,

    /// <summary>Waiting (for the reply to a request, or the report of a judgement from the debuggee). The spinning mark on the mark.</summary>
    Waiting,
}

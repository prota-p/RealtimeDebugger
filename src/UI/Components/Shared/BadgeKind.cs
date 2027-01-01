namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>Kind of the round badge (the value of `data-badge`. The color is chosen by this kind).</summary>
public enum BadgeKind
{
    /// <summary>Recently waited at a finite WaitPoint.</summary>
    Waited,

    /// <summary>An entry pointing to a statement not in the Map.</summary>
    Unbound,

    /// <summary>An ended run.</summary>
    Terminated,

    /// <summary>Something added since the person last looked (a count, or the word on a row).</summary>
    New,
}

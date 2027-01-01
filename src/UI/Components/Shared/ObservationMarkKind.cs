namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>Kind of the observation mark (told by shape). For the rules, see coding-standards-ui.md「粒度と種類のアイコン」.</summary>
public enum ObservationMarkKind
{
    /// <summary>Value recording (Tracepoint). Diamond.</summary>
    Trace,

    /// <summary>Finite wait (WaitPoint. Passes if left alone). Round clock.</summary>
    WaitFinite,

    /// <summary>Infinite wait (WaitPoint. Held until a person releases it). Pause in a circle.</summary>
    WaitInfinite,

    /// <summary>Expression (Watch Expression). Diamond in parentheses.</summary>
    Expression,

    /// <summary>Observation set.</summary>
    Set,

    /// <summary>A value read now (Inspect).</summary>
    Read,
}

/// <summary>State of the observation mark (told by fill). Unclickable marks (on the fact side) are always <see cref="On"/>.</summary>
public enum ObservationMarkState
{
    /// <summary>Exists / on (filled).</summary>
    On,

    /// <summary>Off (hollow). Only value recording has it.</summary>
    Off,

    /// <summary>Has a problem (`!` overlaid on the filled base shape). Value recording and wait have it.</summary>
    Problem,
}

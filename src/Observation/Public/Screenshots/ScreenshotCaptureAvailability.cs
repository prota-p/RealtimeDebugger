namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Whether this debugger can capture the screen (current state of the whole debugger. Lamp). When it cannot, capture does not start even with the intent of a `Screenshot`.</summary>
[Governance.ExternalShape]
public enum ScreenshotCaptureAvailability
{
    /// <summary>Can capture.</summary>
    Available,

    /// <summary>Cannot capture in this environment (no capture implementation, or it could not be loaded. Such as other than Windows).</summary>
    NotSupported,

    /// <summary>There is no output location (`.rtd/`), so captured screens cannot be stored.</summary>
    NoOutput,

    /// <summary>The capture worker stopped with an exception (no capture until the debugger is restarted).</summary>
    Stopped,
}

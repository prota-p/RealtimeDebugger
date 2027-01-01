namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Kind of a configuration entry. One <see cref="ObservationConfigurationBindingReport"/> is produced per kind.</summary>
/// <remarks>
/// Appears in HTTP JSON as a camelCase name (`tracepoint` / `watchExpression` / `waitPoint` / `screenshot`). The UI holds the display strings.
/// <see cref="Screenshot"/> is a kind the debugger itself realizes, so it does not appear in <see cref="ObservationConfigurationBindingReport"/>;
/// its judgment appears in `Screenshot Coverage`, per run (configuration-persistence.md「観測設定の適用モデル」).
/// </remarks>
[Governance.ExternalShape]
public enum ObservationConfigurationKind
{
    /// <summary>Tracepoint.</summary>
    Tracepoint,

    /// <summary>Watch Expression.</summary>
    WatchExpression,

    /// <summary>WaitPoint.</summary>
    WaitPoint,

    /// <summary>`Screenshot`.</summary>
    Screenshot,
}

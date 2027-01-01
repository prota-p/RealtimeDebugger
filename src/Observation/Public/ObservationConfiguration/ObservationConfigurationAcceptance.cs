namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Acceptance Result returned synchronously for a configuration operation. The result of input validation, the binding judgment for all connected builds, and the Revision after acceptance.</summary>
/// <remarks>
/// binding is a judgment against the connected builds, so it is empty when there is no run (whether Bound or Unbound is unknown).
/// The compile results of Watch Expressions are an asynchronous notification with a round trip to the debuggee and do not appear here (read them later from the read port).
/// </remarks>
/// <param name="IsAccepted">Whether it was accepted. If rejected, the configuration does not change.</param>
/// <param name="Revision">Revision of the configuration after acceptance (one for the whole configuration. Monotonically increasing). If rejected, the current value.</param>
/// <param name="ValidationErrors">Reasons for rejection. Empty when accepted.</param>
/// <param name="BindingReports">binding per connected build and per configuration kind. Contains all entries of that kind, not only the changed ones.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationAcceptance(
    bool IsAccepted,
    long Revision,
    IReadOnlyList<ObservationConfigurationValidationError> ValidationErrors,
    IReadOnlyList<ObservationConfigurationBindingReport> BindingReports)
{
    public static ObservationConfigurationAcceptance Rejected(IReadOnlyList<ObservationConfigurationValidationError> validationErrors, long currentRevision)
        => new(IsAccepted: false, currentRevision, validationErrors, []);

    public static ObservationConfigurationAcceptance Accepted(long revision, IReadOnlyList<ObservationConfigurationBindingReport> bindingReports)
        => new(IsAccepted: true, revision, [], bindingReports);
}

/// <summary>One input validation failure. The reason is an enum, and the location is a path within the configuration (e.g. <c>sets['order-flow'].rows[2].expressions[0]</c>).</summary>
/// <param name="Kind">Kind of rejection.</param>
/// <param name="Location">A row is an index (<c>rows[1]</c>) or project and statement (<c>rows['src/App', 12]</c>); a `Screenshot` is the project.</param>
/// <param name="Detail">Supplement that the location and kind alone do not tell, such as the invalid value. null if none.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationValidationError(
    ObservationConfigurationValidationErrorKind Kind,
    string Location,
    string? Detail);

/// <summary>Kind of input validation failure. Covers only judgments that do not depend on a build (existence of a statement is binding, and a duplicate id is Invalid in the Binding Report).</summary>
[Governance.ExternalShape]
public enum ObservationConfigurationValidationErrorKind
{
    /// <summary>ProjectStableKey does not meet the lexical rules of a relative path based on the `.rtd/` root.</summary>
    InvalidProjectStableKey,

    /// <summary>The id of the Observation Set is empty or not kebab-case (a-z0-9-).</summary>
    InvalidEntryId,

    /// <summary>The name of the Observation Set is empty.</summary>
    MissingName,

    /// <summary>StatementId is negative.</summary>
    InvalidStatementId,

    /// <summary>The expression of a Watch Expression is empty.</summary>
    MissingExpression,

    /// <summary>One row has the same expression twice.</summary>
    DuplicateExpression,

    /// <summary>A number in the extent (<c>extent</c>) of a Watch Expression is out of range (the location is the field of the number, and Detail is the number written and the range).</summary>
    InvalidExtent,

    /// <summary>The step limit (<c>steps</c>) of a Watch Expression is out of range.</summary>
    InvalidSteps,

    /// <summary>The row has no Statement Anchor, and one cannot be added from a connected build either (the reason is in Detail).</summary>
    AnchorUnavailable,

    /// <summary>A field of the Statement Anchor (file, method, text) is empty, or occurrence is negative.</summary>
    InvalidAnchor,

    /// <summary>The row has no value recording (<c>trace</c>), no wait (<c>wait</c>) and no note (<c>note</c>).</summary>
    EmptyRow,

    /// <summary>Wait is outside the finite allowed range, or not in whole milliseconds.</summary>
    InvalidWait,

    /// <summary>The combination of target kind and window selector of a `Screenshot` does not meet the contract (`window` without a selector / `process` or `desktop` with a selector).</summary>
    InvalidScreenshotTarget,

    /// <summary>The named Observation Set, row or `Screenshot` does not exist.</summary>
    EntryNotFound,
}

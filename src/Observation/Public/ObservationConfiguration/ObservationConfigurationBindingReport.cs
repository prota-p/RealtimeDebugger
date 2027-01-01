namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Report of configuration binding results per project × build (a flat list that walks the rows to send in the current set).</summary>
/// <remarks>
/// Rows of sets other than the current set and rows whose value recording is off do not appear (because Bound represents "could be put in the form to send").
/// Judging the same build and the same Revision again is not reported twice. When all results of a kind are gone, a report with empty EntryResults appears only once.
/// </remarks>
/// <param name="ObservationConfigurationKind">Kind of configuration (<see cref="ObservationConfigurationKind.Screenshot"/> does not appear).</param>
/// <param name="Revision">Revision of the judged configuration.</param>
/// <param name="ProjectStableKey">Key of the judged project.</param>
/// <param name="BuildId">Judged build.</param>
/// <param name="EntryResults">Results of that kind. Ordered by row → expression.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationBindingReport(
    ObservationConfigurationKind ObservationConfigurationKind,
    long Revision,
    string ProjectStableKey,
    Guid BuildId,
    IReadOnlyList<ObservationConfigurationEntryBindingResult> EntryResults);

/// <summary>Binding result of one row of the current set (for the expression kind, one expression of the row). The row is referred to by <paramref name="StatementId"/> (a row of the current set at that revision).</summary>
/// <param name="StatementId">StatementId the row refers to.</param>
/// <param name="Expression">For the expression kind (Watch Expression), the expression. null for other kinds.</param>
/// <param name="Status">Whether it was bound (Bound), does not match a statement of the current build (Unbound), or the row is invalid (Invalid).</param>
/// <param name="Reason">Reason for anything other than Bound (a string for display for now). null for Bound.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationEntryBindingResult(
    int StatementId,
    string? Expression,
    ObservationConfigurationEntryBindingStatus Status,
    string? Reason);

/// <summary>Classification of the binding result per entry.</summary>
[Governance.ExternalShape]
public enum ObservationConfigurationEntryBindingStatus
{
    /// <summary>Bound to the current Instrumentation Map and materialized into the send payload. Enqueue, wire delivery and acceptance by the debuggee are not guaranteed.</summary>
    Bound,

    /// <summary>Could not be bound to a statement of the current build (the number is outside the Map, or the Statement Anchor does not match. Normal and routine: statementIds shift when code is edited).</summary>
    Unbound,

    /// <summary>The row is invalid (two rows for the same statement in one set). Not bound regardless of the build.</summary>
    Invalid,
}

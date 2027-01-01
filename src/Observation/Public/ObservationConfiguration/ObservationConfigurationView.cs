using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Current state returned by the configuration read port. The intent (Observation Configuration and Revision), the latest Binding Reports and Applied Reports for the connected builds, and the persistence state.</summary>
/// <remarks>The state can be restored from the read port alone (HTTP is pull only. The UI takes its initial state here and follows differences through events). Judgments of a build whose run has ended are cleared, so viewing after a run ends is served by the UI's snapshot.</remarks>
public sealed record ObservationConfigurationView(
    ObservationConfigurationSnapshot Snapshot,
    IReadOnlyList<ObservationConfigurationBindingReport> BindingReports,
    IReadOnlyList<ObservationConfigurationAppliedReport> AppliedReports,
    ObservationConfigurationPersistenceState Persistence);

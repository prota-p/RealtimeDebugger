using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Snapshot of the debugger state around configuration that does not belong to a run: the current intent (snapshot of the Observation Configuration) and the persistence state.
/// </summary>
/// <remarks>
/// A separate family from the run-dimension Execution Facts (<see cref="RunState"/>), placed at the top level of the store. Both values are immutable records of Observation, so
/// they are held by reference without copying and replaced whole every time they arrive. Where intent meets a run (binding, compile feedback) is held
/// on the run × project side by <see cref="ProjectObservationConfigurationStatus"/>.
/// </remarks>
internal sealed record ObservationConfigurationState(ObservationConfigurationSnapshot Snapshot, ObservationConfigurationPersistenceState Persistence)
{
    /// <summary>State before the initial sync (no intent, persistence disabled).</summary>
    public static readonly ObservationConfigurationState Empty = new(new ObservationConfigurationSnapshot(0, AcceptedObservationConfiguration.Empty), ObservationConfigurationPersistenceState.Disabled);

    /// <summary>The state replaced with the new intent. Returns itself if the revision is the same or older (duplicate, out of order).</summary>
    public ObservationConfigurationState WithSnapshot(ObservationConfigurationSnapshot snapshot) =>
        snapshot.Revision <= Snapshot.Revision ? this : this with { Snapshot = snapshot };

    public ObservationConfigurationState WithPersistence(ObservationConfigurationPersistenceState persistence) =>
        this with { Persistence = persistence };
}

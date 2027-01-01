using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

/// <summary>Source of Truth of the configuration (intent). A ledger that is kept across process sessions and advances the Revision by one on every replacement.</summary>
/// <remarks>Revision 0 means "never configured". Replacement with an empty configuration (clearing everything) advances the Revision, so it can be told apart from never configured.</remarks>
[DomainRole(DomainRole.AggregateRoot)]
internal sealed class ObservationConfigurationRegistry
{
    // Protects: the atomicity of replacing _current and numbering the revision. Does not protect: the snapshot itself (immutable).
    private readonly Lock _snapshotGate = new();
    private ObservationConfigurationSnapshot _current = new(Revision: 0, AcceptedObservationConfiguration.Empty);

    public ObservationConfigurationSnapshot Replace(AcceptedObservationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_snapshotGate)
        {
            var snapshot = new ObservationConfigurationSnapshot(checked(_current.Revision + 1), configuration);
            _current = snapshot;
            return snapshot;
        }
    }

    public ObservationConfigurationSnapshot Current
    {
        get
        {
            lock (_snapshotGate)
            {
                return _current;
            }
        }
    }
}

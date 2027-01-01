using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>The output location and the intent that the tests of the observation sets projection pass in.</summary>
internal static class ObservationSetsProjectionHarness
{
    public static readonly RtdRootState Root = new(@"C:\repo\.rtd");

    public static ObservationConfigurationState StateOf(params ObservationSet[] sets) =>
        StateOf(AcceptedObservationConfiguration.FromSets(sets));

    public static ObservationConfigurationState StateOf(AcceptedObservationConfiguration accepted) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, accepted));
}

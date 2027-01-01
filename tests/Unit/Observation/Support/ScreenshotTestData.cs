using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>A helper to build, briefly in tests, the intent (`Screenshot` entry) passed to the capture worker.</summary>
/// <remarks>Capture starts only in a run that has an intent. Passing the ledger as is takes the same path as real operation (restoring at startup).</remarks>
internal static class ScreenshotTestData
{
    /// <summary>A ledger with one entry whose target is `process` of the default project.</summary>
    public static ObservationConfigurationRegistry ProcessIntent(string projectStableKey = ObservedProcessBuilder.DefaultProjectStableKey)
        => Registry(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(projectStableKey, ScreenshotTargetKind.Process)));

    public static ObservationConfigurationRegistry Registry(AcceptedObservationConfiguration configuration)
    {
        var registry = new ObservationConfigurationRegistry();
        registry.Replace(configuration);
        return registry;
    }
}

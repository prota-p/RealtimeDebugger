namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// The judgment of applying the intent (<see cref="ObservationConfigurationState"/>) to the coordinate system of this build (Instrumentation Map): binding on the debugger side and compile feedback on the debuggee side.
/// </summary>
/// <remarks>
/// It is the product of the coordinate system and the intent, and building the statement index needs the Map, so it is placed next to the coordinate system (<see cref="RunProjectState"/>).
/// The key dimensions of the contents differ (binding is per BuildId and shared by all runs of the same build; compile feedback is per run × build), but
/// readers reach both from a project of the focused run, so they are bundled into one. Both are low-frequency immutable values that change only when configuration changes, and are replaced whole every time they arrive.
/// </remarks>
internal sealed record ProjectObservationConfigurationStatus(ProjectBindings Bindings, ProjectCompilationFeedback CompilationFeedback)
{
    public static readonly ProjectObservationConfigurationStatus None = new(ProjectBindings.None, ProjectCompilationFeedback.None);
}

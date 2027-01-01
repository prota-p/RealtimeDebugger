using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Transformation.Public;

/// <summary>Kind of instrumentation result for the intermediate build output.</summary>
public enum BuildOutputInstrumentationOutcome
{
    /// <summary>Instrumented, and replaced the DLL and PDB (the Map and the source of that time are embedded in the DLL).</summary>
    Instrumented,

    /// <summary>Already instrumented (a rebuild where compilation was skipped). The DLL is not touched.</summary>
    AlreadyInstrumented,

    /// <summary>A form that cannot be instrumented (signed, or no portable PDB in a separate file). Rewrites nothing. The reason is in the warnings.</summary>
    Skipped,

    /// <summary>There are no statements to instrument. Rewrites nothing (not made a warning).</summary>
    NoStatements,
}

/// <summary>Result of instrumenting the intermediate build output.</summary>
/// <param name="Warnings">What to show as build warnings (the reason for skipping, the source having been edited after compilation).</param>
/// <param name="Map">Embedded Map (only when <see cref="BuildOutputInstrumentationOutcome.Instrumented"/>).</param>
/// <param name="DroppedVariableCount">Total number of variables dropped from Locals because it could not be confirmed whether they are byref-like (for diagnostics).</param>
public sealed record BuildOutputInstrumentationResult(
    BuildOutputInstrumentationOutcome Outcome,
    IReadOnlyList<string> Warnings,
    ProjectInstrumentationMap? Map = null,
    int DroppedVariableCount = 0);

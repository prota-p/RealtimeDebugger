using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Transformation.Public;

/// <summary>Kind of instrumentation result.</summary>
public enum AssemblyInstrumentationOutcome
{
    Instrumented,

    /// <summary>Already has the Instrumentation Map resource (a rebuild where compilation was skipped). Rewrites nothing.</summary>
    AlreadyInstrumented,

    /// <summary>Strong-name signed (rewriting breaks the signature). Rewrites nothing.</summary>
    StrongNameSigned,

    /// <summary>There are no statements to instrument (such as all documents being under excluded directories). Rewrites nothing and does not make a Map either.</summary>
    NoStatements,
}

/// <summary>Result of instrumentation. Has content only when <see cref="AssemblyInstrumentationOutcome.Instrumented"/>.</summary>
/// <param name="ChangedSourceFiles">Documents edited after compilation (the embedded content does not match <c>ContentSha256</c> of the Map).</param>
/// <param name="DroppedVariableCount">Total number of variables dropped from Locals because it could not be confirmed whether they are byref-like (for diagnostics).</param>
public sealed record AssemblyInstrumentationResult(
    AssemblyInstrumentationOutcome Outcome,
    byte[]? AssemblyImage = null,
    byte[]? PdbImage = null,
    ProjectInstrumentationMap? Map = null,
    IReadOnlyList<string>? ChangedSourceFiles = null,
    int DroppedVariableCount = 0);

using RealtimeDebugger.Transformation.Infrastructure.BuildOutput;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Transformation.Application;

/// <summary>
/// Instrumentation of the intermediate build output: read the files → <see cref="AssemblyInstrumentationOrchestrator"/> (byte array → byte array) → write out.
/// Unrecoverable failures (the DLL / PDB cannot be read, a runtime type is missing) propagate as exceptions (the CLI turns them into exit code ≠ 0 and stops the build).
/// </summary>
internal sealed class BuildOutputInstrumentationOrchestrator(AssemblyInstrumentationOrchestrator engine)
{
    public BuildOutputInstrumentationResult Instrument(BuildOutputInstrumentationRequest request, IReadOnlyList<string> referencePaths)
    {
        var pdbImage = BuildOutputFiles.ReadPortablePdb(request.PdbPath);
        if (pdbImage is null)
        {
            return Skipped($"No portable PDB next to the assembly ({request.PdbPath}). Instrumentation needs DebugType 'portable'; the assembly was left as compiled.");
        }

        var result = engine.Instrument(new AssemblyInstrumentationRequest(
            File.ReadAllBytes(request.AssemblyPath),
            pdbImage,
            request.RuntimeAssemblyPath,
            referencePaths,
            request.ProjectDirectory,
            request.ExcludedDirectories,
            request.ProjectName,
            ProjectStableKeyResolver.Resolve(request.ProjectDirectory, request.StableKeySuffix),
            request.EmbedSourceSnapshot,
            request.ExecutionNodes,
            request.BuildId));

        switch (result.Outcome)
        {
            case AssemblyInstrumentationOutcome.AlreadyInstrumented:
                return new BuildOutputInstrumentationResult(BuildOutputInstrumentationOutcome.AlreadyInstrumented, []);

            case AssemblyInstrumentationOutcome.StrongNameSigned:
                return Skipped($"The assembly is strong-name signed ({request.AssemblyPath}). Rewriting would break the signature; the assembly was left as compiled.");

            case AssemblyInstrumentationOutcome.NoStatements:
                return new BuildOutputInstrumentationResult(BuildOutputInstrumentationOutcome.NoStatements, []);

            default:
                // The DLL (the embedded Map = the mark of being instrumented) is replaced last, so even if this fails midway the next build instruments again
                BuildOutputFiles.ReplaceInPlace(request.PdbPath, result.PdbImage!);
                BuildOutputFiles.ReplaceInPlace(request.AssemblyPath, result.AssemblyImage!);

                return new BuildOutputInstrumentationResult(
                    BuildOutputInstrumentationOutcome.Instrumented,
                    [.. result.ChangedSourceFiles!.Select(path =>
                        $"Source file changed after compilation: {path}. The build snapshot holds the edited content, not the compiled one.")],
                    result.Map,
                    DroppedVariableCount: result.DroppedVariableCount);
        }
    }

    private static BuildOutputInstrumentationResult Skipped(string warning) =>
        new(BuildOutputInstrumentationOutcome.Skipped, [warning]);
}

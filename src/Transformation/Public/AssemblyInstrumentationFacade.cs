using RealtimeDebugger.Transformation.Application;
using RealtimeDebugger.Transformation.Domain.Services;
using RealtimeDebugger.Transformation.Infrastructure.Assemblies;
using RealtimeDebugger.Transformation.Infrastructure.BuildOutput;

namespace RealtimeDebugger.Transformation.Public;

/// <summary>Public entry point of the IL engine: instruments a compiled assembly (DLL + PDB).</summary>
/// <remarks>
/// Composition of the parts is also done here (by hand without a DI container, because this is a batch CLI). There are 2 entry points: <see cref="Instrument"/>, byte array → byte array
/// (writing out is the caller's job. This guarantees independence from the host), and <see cref="InstrumentBuildOutput"/>, which replaces the intermediate output on disk
/// (CLI. Both MSBuild and the ILPostProcessor of Unity call this one in a child process).
/// Unrecoverable input defects (the PDB cannot be read, a runtime type is missing) propagate as exceptions.
/// </remarks>
public static class AssemblyInstrumentationFacade
{
    public static AssemblyInstrumentationResult Instrument(AssemblyInstrumentationRequest request)
    {
        using var referencedTypes = new ReferenceAssemblyTypeInspector(request.ReferencePaths);
        return CreateEngine(referencedTypes).Instrument(request);
    }

    public static BuildOutputInstrumentationResult InstrumentBuildOutput(BuildOutputInstrumentationRequest request)
    {
        var referencePaths = BuildOutputFiles.ReadReferenceList(request.ReferenceListPath);
        using var referencedTypes = new ReferenceAssemblyTypeInspector(referencePaths);
        return new BuildOutputInstrumentationOrchestrator(CreateEngine(referencedTypes)).Instrument(request, referencePaths);
    }

    private static AssemblyInstrumentationOrchestrator CreateEngine(ReferenceAssemblyTypeInspector referencedTypes)
    {
        var sourceFiles = new PhysicalSourceFileSystem();
        return new AssemblyInstrumentationOrchestrator(
            new InstrumentationPlanner(sourceFiles, referencedTypes),
            new ProbeWeaver(),
            sourceFiles);
    }
}

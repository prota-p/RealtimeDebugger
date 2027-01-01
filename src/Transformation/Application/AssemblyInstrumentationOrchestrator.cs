using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Transformation.Application.Conversion;
using RealtimeDebugger.Transformation.Domain.Models.Planning;
using RealtimeDebugger.Transformation.Domain.Services;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Transformation.Application;

/// <summary>
/// Wiring of the IL engine: check for already instrumented / signed → plan (PDB + IL) → repack into the Map → read the source → apply (Cecil. Embeds the Map and the source).
/// Byte array → byte array; does not write files (writing out is the caller's job: the CLI from MSBuild / the ILPostProcessor of Unity).
/// </summary>
internal sealed class AssemblyInstrumentationOrchestrator(InstrumentationPlanner planner, ProbeWeaver weaver, ISourceFileSystem sourceFiles)
{
    public AssemblyInstrumentationResult Instrument(AssemblyInstrumentationRequest request)
    {
        InstrumentationPlan plan;
        using (var assembly = new CompiledAssembly(request.AssemblyImage, request.PdbImage))
        {
            if (assembly.HasManifestResource(InstrumentationMapFile.EmbeddedMapResourceName))
            {
                return new AssemblyInstrumentationResult(AssemblyInstrumentationOutcome.AlreadyInstrumented);
            }

            if (assembly.IsStrongNameSigned)
            {
                return new AssemblyInstrumentationResult(AssemblyInstrumentationOutcome.StrongNameSigned);
            }

            var projectDirectory = Path.GetFullPath(request.ProjectDirectory);
            plan = planner.Plan(assembly, new SourceDocumentPolicy(projectDirectory, request.ExcludedDirectories), request.ExecutionNodes);
        }

        // Adding the registration type and the Map without any statements would register a project with nothing to observe
        if (plan.Statements.Count == 0)
        {
            return new AssemblyInstrumentationResult(AssemblyInstrumentationOutcome.NoStatements);
        }

        var map = InstrumentationMapConverter.ToMap(
            plan,
            request.BuildId ?? Guid.NewGuid(),
            Path.GetFullPath(request.ProjectDirectory),
            request.ProjectName,
            request.ProjectStableKey,
            sourceFiles);

        List<(string Name, byte[] Content)> resources = [(InstrumentationMapFile.EmbeddedMapResourceName, ProjectInstrumentationMapSerializer.SerializeCompressed(map))];
        string[] changedSourceFiles = [];
        if (request.EmbedSourceSnapshot)
        {
            var sourceSnapshot = map.FileMappings
                .Zip(plan.Documents, (fileMapping, document) => (fileMapping, Content: sourceFiles.ReadAllBytes(document.AbsolutePath)))
                .ToArray();
            changedSourceFiles = [.. sourceSnapshot
                .Where(file => SourceContentHash.Compute(file.Content) != file.fileMapping.ContentSha256)
                .Select(file => file.fileMapping.FileRelativePath)];
            resources.Add((
                InstrumentationMapFile.EmbeddedSourceSnapshotResourceName,
                SourceSnapshotArchive.Create([.. sourceSnapshot.Select(file => (file.fileMapping.FileRelativePath, file.Content))])));
        }

        var (assemblyImage, pdbImage) = weaver.Weave(
            request.AssemblyImage,
            request.PdbImage,
            plan,
            request.RuntimeAssemblyPath,
            [.. request.ReferencePaths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            resources);

        return new AssemblyInstrumentationResult(
            AssemblyInstrumentationOutcome.Instrumented,
            assemblyImage,
            pdbImage,
            map,
            changedSourceFiles,
            plan.DroppedVariableCount);
    }
}

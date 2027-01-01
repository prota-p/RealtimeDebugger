using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Fixtures.Instrumentation;

/// <summary>
/// Builds a ProjectRuntimeState that has statementCount statements.
/// Tests that need variable declarations show the target statement and (Name, StaticType) in the arguments.
/// </summary>
/// <remarks>
/// Each static type gets a number in StaticTypes of the Map, and number → type returns the given Type as is (the same as instrumented code answering with <c>typeof</c>).
/// </remarks>
internal static class ProjectRuntimeStateFactory
{
    public static ProjectRuntimeState Create(int statementCount)
        => Create(statementCount, statementId: -1);

    public static ProjectRuntimeState Create(
        int statementCount,
        int statementId,
        params (string Name, Type StaticType)[] variables)
    {
        var staticTypes = variables.Select(variable => variable.StaticType).Distinct().ToList();
        var map = InstrumentationMapFactory.Map(
            projectName: "TestProject",
            statements: [.. Enumerable.Range(0, statementCount).Select(_ => InstrumentationMapFactory.Statement())],
            staticTypes: [.. staticTypes.Select(type => type.AssemblyQualifiedName!)]);

        if (statementId >= 0 && statementId < statementCount)
        {
            map.StatementMappings[statementId].Locals.AddRange(
                variables.Select(variable => InstrumentationMapFactory.Local(variable.Name, staticTypes.IndexOf(variable.StaticType))));
        }

        return new ProjectRuntimeState(map, EmbeddedBuildOf(map), id => id >= 0 && id < staticTypes.Count ? staticTypes[id] : null);
    }

    /// <summary>A build with the Map (gzipped JSON) embedded. The Map of a test may not pass shape validation, so this is created without going through the validation of serialization.</summary>
    public static EmbeddedBuild EmbeddedBuildOf(ProjectInstrumentationMap map, byte[]? sourceSnapshotArchive = null)
    {
        using var output = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest))
        {
            System.Text.Json.JsonSerializer.Serialize(gzip, map);
        }

        return new(output.ToArray(), sourceSnapshotArchive);
    }
}

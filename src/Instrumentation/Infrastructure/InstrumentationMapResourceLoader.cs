using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Protocol.InstrumentationMap;
using System;
using System.IO;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Infrastructure;

/// <summary>Reads the contents of a build (the Map and the source) from the embedded resources of an instrumented assembly.</summary>
/// <remarks>
/// The technical details of resource I/O and deserialization are isolated here, and the Domain aggregate (ProjectRuntimeState)
/// is responsible only for building pure data from the loaded map. The serialization contract is fixed in
/// <see cref="ProjectInstrumentationMapSerializer"/> of Protocol, and the resource names in <see cref="InstrumentationMapFile"/>.
/// </remarks>
internal static class InstrumentationMapResourceLoader
{
    /// <summary>Reads the embedded bytes as is, without decompressing (the form passed to the debugger).</summary>
    public static EmbeddedBuild ReadEmbeddedBuild(Assembly assembly)
    {
        if (assembly == null)
            throw new ArgumentNullException(nameof(assembly));

        using var map = assembly.GetManifestResourceStream(InstrumentationMapFile.EmbeddedMapResourceName)
            ?? throw new FileNotFoundException(
                $"Resource '{InstrumentationMapFile.EmbeddedMapResourceName}' not found in assembly '{assembly.FullName}'.");
        using var snapshot = assembly.GetManifestResourceStream(InstrumentationMapFile.EmbeddedSourceSnapshotResourceName);
        return new EmbeddedBuild(ReadAll(map), snapshot is null ? null : ReadAll(snapshot));
    }

    /// <summary>Decompresses and reads the embedded Map.</summary>
    public static ProjectInstrumentationMap ExpandMap(EmbeddedBuild embeddedBuild)
    {
        using var compressed = new MemoryStream(embeddedBuild.CompressedMap);
        return ProjectInstrumentationMapSerializer.DeserializeCompressed(compressed)
            ?? throw new InvalidDataException(
                $"Deserialization of resource '{InstrumentationMapFile.EmbeddedMapResourceName}' resulted in null.");
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

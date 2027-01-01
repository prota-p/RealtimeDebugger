using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Build contents embedded in the instrumented DLL (kept as the raw bytes in the form passed to the debugger; the debuggee does not read the contents).</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class EmbeddedBuild
{
    public EmbeddedBuild(byte[] compressedMap, byte[]? sourceSnapshotArchive)
    {
        CompressedMap = compressedMap ?? throw new ArgumentNullException(nameof(compressedMap));
        SourceSnapshotArchive = sourceSnapshotArchive;
    }

    /// <summary>Gzipped JSON of the Map (<c>ProjectInstrumentationMap.json.gz</c>).</summary>
    public byte[] CompressedMap { get; }

    /// <summary>Zip of the source at that time (<c>source-snapshot.zip</c>). null for builds that turned embedding off.</summary>
    public byte[]? SourceSnapshotArchive { get; }
}

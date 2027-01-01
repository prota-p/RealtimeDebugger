using System.Text;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Tests.Fixtures.Protocol;

/// <summary>Creates, from a Map and sources, a registration message of the same form as the debuggee sends (gzipped Map, zipped sources).</summary>
internal static class ProjectRegistrationMessages
{
    /// <param name="sources">Relative path in the Map → source at the time. When null, a build that did not embed the source (NOT_EMBEDDED).</param>
    public static ProjectRegistrationMessage From(
        ProjectInstrumentationMap map,
        IReadOnlyDictionary<string, string>? sources = null,
        string? projectName = null) => new()
        {
            BuildIdGuid = map.BuildId,
            ProjectName = projectName ?? map.ProjectName,
            InstrumentationMapBytes = ProjectInstrumentationMapSerializer.SerializeCompressed(map),
            SourceSnapshotBytes = sources is null ? null : Archive(sources),
            SourceSnapshotStatus = sources is null ? SourceSnapshotStatus.NotEmbedded : SourceSnapshotStatus.Included,
        };

    /// <summary>The zip of the sources (entry names are <see cref="SourceSnapshotArchive.EntryName"/>).</summary>
    public static byte[] Archive(IReadOnlyDictionary<string, string> sources)
        => SourceSnapshotArchive.Create([.. sources.Select(source => (source.Key, Encoding.UTF8.GetBytes(source.Value)))]);
}

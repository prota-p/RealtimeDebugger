using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the Domain ProjectRuntimeState to the Protocol <see cref="ProjectRegistrationMessage"/>.</summary>
/// <remarks>The Map and the source are carried as the raw bytes embedded in the DLL. Fitting them within the limit of one message is up to the sending side (<see cref="ProjectRegistrationSizeLimiter"/>).</remarks>
internal static class ProjectRegistrationMessageConverter
{
    public static ProjectRegistrationMessage Convert(ProjectRuntimeState projectState)
    {
        var map = projectState.ProjectInstrumentationMap;
        var embeddedBuild = projectState.EmbeddedBuild;

        return new ProjectRegistrationMessage
        {
            BuildIdGuid = map.BuildId,
            ProjectName = map.ProjectName,
            InstrumentationMapBytes = embeddedBuild.CompressedMap,
            SourceSnapshotBytes = embeddedBuild.SourceSnapshotArchive,
            SourceSnapshotStatus = embeddedBuild.SourceSnapshotArchive is null ? SourceSnapshotStatus.NotEmbedded : SourceSnapshotStatus.Included,
        };
    }
}

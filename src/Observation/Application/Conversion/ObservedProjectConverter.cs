using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <remarks>Expanding the Map and judging the validity of the input are the caller's responsibility.</remarks>
internal static class ObservedProjectConverter
{
    /// <param name="readableProjectRoot">Folder of the project that may be read as the current disk (empty if there is none; Code then draws only the snapshot).</param>
    public static ObservedProject Convert(
        ProjectRegistrationMessage message,
        ProjectInstrumentationMap instrumentationMap,
        string? readableProjectRoot,
        FlightRecorderRetention flightRecorderRetention)
        => new(
            buildId: message.BuildIdGuid,
            projectName: message.ProjectName,
            projectRootPath: readableProjectRoot ?? string.Empty,
            instrumentationMap: instrumentationMap,
            flightRecorderRetention: flightRecorderRetention);
}

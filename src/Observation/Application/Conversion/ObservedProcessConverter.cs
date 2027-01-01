using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class ObservedProcessConverter
{
    /// <remarks>The caller (the entry point of registration) checks that the run has a start time before calling this.</remarks>
    public static ObservedProcess Convert(ProcessRegistrationMessage message, Guid webSocketClientId, int? confirmedProcessId = null) => new(
        processId: message.ProcessIdOrNull,
        processName: message.ProcessName,
        startTime: message.RunStartedAt.GetValueOrDefault(),
        commandLineArgs: message.CommandLineArgs,
        machineName: message.MachineName,
        runId: message.RunIdGuid,
        userLabel: message.UserLabel,
        entryAssemblyName: message.EntryAssemblyName,
        webSocketClientId: webSocketClientId,
        confirmedProcessId: confirmedProcessId);
}

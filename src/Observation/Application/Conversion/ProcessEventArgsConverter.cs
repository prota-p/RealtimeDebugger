using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class ProcessEventArgsConverter
{
    public static ProcessConnectedEventArgs ConvertConnected(ObservedProcess process)
    {
        return new ProcessConnectedEventArgs
        {
            ProcessId = process.ProcessId,
            ProcessName = process.ProcessName,
            MachineName = process.MachineName,
            RunStartedAt = process.RunStartedAt,
            RunId = process.RunId
        };
    }

    public static ProcessTerminatedEventArgs ConvertTerminated(ObservedProcess terminatedProcess)
    {
        return new ProcessTerminatedEventArgs
        {
            ProcessId = terminatedProcess.ProcessId,
            ProcessName = terminatedProcess.ProcessName,
            RunId = terminatedProcess.RunId,
            End = terminatedProcess.End ?? new RunEnd(RunEndKind.Disconnected, terminatedProcess.LastReceivedTickSeq),
            Unrecorded = terminatedProcess.Unrecorded
        };
    }
}

using RealtimeDebugger.Instrumentation.Domain.Models.Runs;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the run identity and its external metadata to the Protocol <see cref="ProcessRegistrationMessage"/>.</summary>
/// <remarks>Obtaining environment state (Process / Environment / git) is the caller's responsibility. This only repacks the received values, purely. Missing metadata (null) is mapped to an empty string on the wire.</remarks>
internal static class ProcessRegistrationMessageConverter
{
    public static ProcessRegistrationMessage Convert(
        RunIdentity runIdentity,
        string commandLineArgs,
        string machineName)
        => new ProcessRegistrationMessage
        {
            ProcessIdOrNull = runIdentity.ProcessId,
            ProcessName = runIdentity.ProcessName,
            RunStartedAt = runIdentity.RunStartedAt,
            CommandLineArgs = commandLineArgs,
            MachineName = machineName,
            RunIdGuid = runIdentity.RunId,
            EntryAssemblyName = runIdentity.EntryAssemblyName ?? string.Empty,
            UserLabel = runIdentity.UserLabel ?? string.Empty
        };
}

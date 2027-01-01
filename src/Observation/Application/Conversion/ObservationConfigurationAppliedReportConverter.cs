using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using PublicCompilationResult = RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Converts the Protocol <see cref="ObservationConfigurationAppliedMessage"/> to the Public model. The address is run id + BuildId + ProjectStableKey (the same vocabulary as the Binding Report), and Revision is the value the debuggee echoed.</summary>
internal static class ObservationConfigurationAppliedReportConverter
{
    public static ObservationConfigurationAppliedReport Convert(ObservedProcess process, ObservedProject project, ObservationConfigurationAppliedMessage message)
    {
        var results = new PublicCompilationResult[message.WatchExpressionResults.Count];
        for (var i = 0; i < message.WatchExpressionResults.Count; i++)
        {
            results[i] = TraceValueExpressionCompilationResultConverter.Convert(message.WatchExpressionResults[i]);
        }

        return new ObservationConfigurationAppliedReport(process.RunId, project.BuildId, project.ProjectStableKey, message.Revision, message.AppliedTickSeq, results);
    }
}

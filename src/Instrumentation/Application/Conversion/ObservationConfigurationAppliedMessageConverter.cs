using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the applied revision and the Domain compilation results to the Protocol <see cref="ObservationConfigurationAppliedMessage"/>.</summary>
internal static class ObservationConfigurationAppliedMessageConverter
{
    public static ObservationConfigurationAppliedMessage Convert(
        Guid buildId,
        long revision,
        ulong appliedTickSeq,
        IReadOnlyList<DomainCompilationResult> watchExpressionResults)
    {
        if (watchExpressionResults == null)
        {
            throw new ArgumentNullException(nameof(watchExpressionResults));
        }

        var message = new ObservationConfigurationAppliedMessage
        {
            BuildIdGuid = buildId,
            Revision = revision,
            AppliedTickSeq = appliedTickSeq
        };

        for (var i = 0; i < watchExpressionResults.Count; i++)
        {
            message.WatchExpressionResults.Add(TraceValueExpressionCompilationResultMessageConverter.Convert(watchExpressionResults[i]));
        }

        return message;
    }
}

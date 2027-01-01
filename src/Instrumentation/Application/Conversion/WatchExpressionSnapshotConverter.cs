using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the Watch Expressions of the Protocol <see cref="ProjectObservationConfigurationSnapshot"/> to the Domain input contract.</summary>
/// <remarks>The validity of an expression (parsing, type resolution) is not judged here; compilation (<see cref="Domain.Services.TraceValueExpressionCompiler"/>) accepts/rejects per entry.</remarks>
internal static class WatchExpressionSnapshotConverter
{
    public static IReadOnlyList<WatchExpressionRequest> ConvertEntries(ProjectObservationConfigurationSnapshot snapshot)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        var entries = new WatchExpressionRequest[snapshot.WatchExpressions.Count];
        for (var i = 0; i < snapshot.WatchExpressions.Count; i++)
        {
            var entry = snapshot.WatchExpressions[i];
            // The debugger checks the range before sending. Even if an out-of-range number arrives, never run past the limit (same as Inspect)
            var steps = entry.HasSteps
                ? Math.Max(1, Math.Min(entry.Steps, TraceValueStepBudget.MaxLimit))
                : TraceValueStepBudget.DefaultLimit;
            entries[i] = new WatchExpressionRequest(
                entry.StatementId, entry.Expression ?? string.Empty, TraceValueExtentMessageConverter.ForWatch(entry.Extent), steps);
        }

        return entries;
    }
}

using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the WaitPoints of the Protocol <see cref="ProjectObservationConfigurationSnapshot"/> to the Domain input contract.</summary>
/// <remarks>Assumes that the limit of the Wait value was already validated on the debugger side, and folds (wait_ms, infinite) on the wire into the single Domain representation (<see cref="Timeout.Infinite"/> = indefinite).</remarks>
internal static class WaitPointSnapshotConverter
{
    public static IReadOnlyList<WaitPointRuntimeEntry> ConvertEntries(ProjectObservationConfigurationSnapshot snapshot)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        var entries = new WaitPointRuntimeEntry[snapshot.WaitPoints.Count];
        for (var i = 0; i < snapshot.WaitPoints.Count; i++)
        {
            var entry = snapshot.WaitPoints[i];
            entries[i] = new WaitPointRuntimeEntry(
                entry.StatementId,
                entry.Infinite ? Timeout.Infinite : entry.WaitMs);
        }

        return entries;
    }
}

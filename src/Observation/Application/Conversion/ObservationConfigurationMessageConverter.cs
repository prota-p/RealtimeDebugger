using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using ProtocolWatchExpressionEntry = RealtimeDebugger.Protocol.Messages.WatchExpressionEntry;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Converts the bound accepted state (one version) to one Protocol message. The Applied Report echoes Revision.</summary>
internal static class ObservationConfigurationMessageConverter
{
    public static ObservationConfigurationMessage Convert(long revision, IReadOnlyCollection<ProjectObservationConfigurationPayload> projects)
    {
        var message = new ObservationConfigurationMessage
        {
            Revision = revision
        };

        foreach (var project in projects)
        {
            var snapshot = new ProjectObservationConfigurationSnapshot
            {
                BuildIdGuid = project.BuildId
            };
            snapshot.EnabledTracepointBits.AddRange(project.TracepointBits);
            snapshot.LocalsNotRecordedBits.AddRange(project.LocalsNotRecordedBits);

            foreach (var entry in project.WatchExpressions)
            {
                snapshot.WatchExpressions.Add(ToEntry(entry));
            }

            foreach (var entry in project.WaitPoints)
            {
                var infinite = entry.Wait == System.Threading.Timeout.InfiniteTimeSpan;
                snapshot.WaitPoints.Add(new WaitPointEntry
                {
                    StatementId = entry.StatementId,
                    WaitMs = infinite ? 0 : (int)entry.Wait.TotalMilliseconds,
                    Infinite = infinite
                });
            }

            message.ProjectSnapshots.Add(snapshot);
        }

        return message;
    }

    // Do not send default numbers (the debuggee fills them with the Watch Expression defaults)
    private static ProtocolWatchExpressionEntry ToEntry(WatchExpressionBinding binding)
    {
        var watchExpression = binding.WatchExpression.Normalized();
        var entry = new ProtocolWatchExpressionEntry
        {
            StatementId = binding.StatementId,
            Expression = watchExpression.Expression
        };

        if (!watchExpression.HasDefaultExtent)
        {
            var extent = new TraceValueExtent();
            if (watchExpression.Depth is { } depth)
            {
                extent.Depth = depth;
            }

            if (watchExpression.Elements is { } elements)
            {
                extent.Elements = elements;
            }

            if (watchExpression.Chars is { } chars)
            {
                extent.Chars = chars;
            }

            entry.Extent = extent;
        }

        if (watchExpression.Steps is { } steps)
        {
            entry.Steps = steps;
        }

        return entry;
    }
}

using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Build Snapshot that arrived at project registration: the source zip (null if it did not arrive), and the reason why it did not arrive.</summary>
internal readonly record struct DeliveredSourceSnapshot(byte[]? Archive, BuildSnapshotMissingReason AbsentReason)
{
    /// <summary>Reads it from the registration message. A build that turned it off is "no snapshot"; a registration that dropped it, is broken, or does not claim a status is "not accepted".</summary>
    public static DeliveredSourceSnapshot From(ProjectRegistrationMessage message) => message.SourceSnapshotStatus switch
    {
        SourceSnapshotStatus.Included when message.SourceSnapshotBytes is { } archive => new(archive, BuildSnapshotMissingReason.Rejected),
        SourceSnapshotStatus.NotEmbedded => new(null, BuildSnapshotMissingReason.NoSourceSnapshot),
        _ => new(null, BuildSnapshotMissingReason.Rejected),
    };
}

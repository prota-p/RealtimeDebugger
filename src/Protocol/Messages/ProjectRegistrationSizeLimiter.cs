using Google.Protobuf;
using RealtimeDebugger.Protocol.Transport;

namespace RealtimeDebugger.Protocol.Messages;

/// <summary>Fits a <see cref="ProjectRegistrationMessage"/> within the receiver's limit for one message before it is sent.</summary>
/// <remarks>
/// The receiver closes the whole connection on a single message over the limit. Registration is possible without the source, so the source is removed first (<see cref="SourceSnapshotStatus.TooLarge"/>);
/// if the Map alone still does not fit, the Map is removed too (the debugger rejects a registration without a Map and reports it as a Notice). The message is never split.
/// </remarks>
public static class ProjectRegistrationSizeLimiter
{
    /// <summary>Size limit of one registration message. The receive limit minus a margin for the Envelope.</summary>
    public const int MaxRegistrationBytes = WebSocketMessageBroker.MaxMessageBytes - (64 * 1024);

    public static ProjectRegistrationFit Fit(ProjectRegistrationMessage message, int maxBytes)
    {
        if (message.CalculateSize() <= maxBytes)
        {
            return ProjectRegistrationFit.Fits;
        }

        if (!message.SourceSnapshot.IsEmpty)
        {
            message.SourceSnapshot = ByteString.Empty;
            message.SourceSnapshotStatus = SourceSnapshotStatus.TooLarge;
            if (message.CalculateSize() <= maxBytes)
            {
                return ProjectRegistrationFit.SourceSnapshotDropped;
            }
        }

        message.InstrumentationMap = ByteString.Empty;
        return ProjectRegistrationFit.MapDropped;
    }
}

/// <summary>Result of fitting a registration within the limit.</summary>
public enum ProjectRegistrationFit
{
    Fits,

    /// <summary>The source was removed (the debugger records "no snapshot").</summary>
    SourceSnapshotDropped,

    /// <summary>The Map was removed too (the debugger rejects the registration).</summary>
    MapDropped,
}

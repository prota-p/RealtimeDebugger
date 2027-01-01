using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the end signal of a run to the Protocol <see cref="RunEndMessage"/>.</summary>
internal static class RunEndMessageConverter
{
    /// <param name="lastAttemptedTickSeq">Number of the last tick that was attempted to be sent. null if no tick was ever attempted (the field is absent).</param>
    public static RunEndMessage Convert(ulong? lastAttemptedTickSeq)
    {
        var message = new RunEndMessage();
        if (lastAttemptedTickSeq is { } lastTickSeq)
        {
            message.LastTickSeq = lastTickSeq;
        }

        return message;
    }
}

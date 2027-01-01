using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>A test double of the sending side that records sent messages. Lets tests observe and await responses sent fire-and-forget.</summary>
/// <remarks>
/// An InspectResponse is awaited with a <see cref="TaskCompletionSource{TResult}"/> per requestId.
/// Waiting by polling depends on the wall clock and cannot proceed until the next poll cycle rather than the moment the response comes, so the sending itself is the signal.
/// </remarks>
internal sealed class RecordingObservationMessageSender : IObservationMessageSender
{
    // Protects: the list of recorded messages and the response signal per requestId (sending comes from the evaluation thread, and observation from the test thread).
    private readonly Lock _messagesGate = new();
    private readonly List<IProtocolMessage> _messages = [];
    private readonly Dictionary<string, TaskCompletionSource<InspectResponseMessage>> _inspectResponses = [];

    public Task SendAsync(IProtocolMessage message, CancellationToken ct = default)
    {
        lock (_messagesGate)
        {
            _messages.Add(message);
            if (message is InspectResponseMessage response)
            {
                GetOrCreateResponseSource(response.RequestId).TrySetResult(response);
            }
        }

        return Task.CompletedTask;
    }

    public bool TryGetInspectResponse(string requestId, out InspectResponseMessage response)
    {
        lock (_messagesGate)
        {
            response = _messages.OfType<InspectResponseMessage>().FirstOrDefault(m => m.RequestId == requestId)!;
            return response != null;
        }
    }

    /// <summary>Waits until the InspectResponse for the requestId is sent (the limit is <see cref="UnitTimeouts.Hang"/>).</summary>
    public Task<InspectResponseMessage> WaitForInspectResponseAsync(string requestId)
    {
        Task<InspectResponseMessage> pending;
        lock (_messagesGate)
        {
            pending = GetOrCreateResponseSource(requestId).Task;
        }

        return pending.WaitAsync(UnitTimeouts.Hang,TestContext.Current.CancellationToken);
    }

    private TaskCompletionSource<InspectResponseMessage> GetOrCreateResponseSource(string requestId)
    {
        if (!_inspectResponses.TryGetValue(requestId, out var source))
        {
            source = new TaskCompletionSource<InspectResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inspectResponses.Add(requestId, source);
        }

        return source;
    }
}

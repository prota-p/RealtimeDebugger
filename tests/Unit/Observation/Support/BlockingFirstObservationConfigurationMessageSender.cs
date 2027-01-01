using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using System.Collections.Concurrent;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

internal sealed class BlockingFirstObservationConfigurationMessageSender : IObservationConfigurationMessageSender
{
    private readonly TaskCompletionSource _firstSendEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _releaseFirstSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<SentObservationConfigurationMessage> _sent = new();
    private int _callCount;

    public Task FirstSendEntered => _firstSendEntered.Task;

    public int CallCount => Volatile.Read(ref _callCount);

    public IReadOnlyList<SentObservationConfigurationMessage> Sent => _sent.ToArray();

    public async Task<bool> SendAsync(
        Guid clientId,
        IProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        var callNumber = Interlocked.Increment(ref _callCount);
        if (callNumber == 1)
        {
            _firstSendEntered.TrySetResult();
            await _releaseFirstSend.Task.WaitAsync(cancellationToken);
        }

        _sent.Enqueue(new(clientId, message));
        return true;
    }

    public void ReleaseFirstSend() => _releaseFirstSend.TrySetResult();
}

internal sealed record SentObservationConfigurationMessage(Guid ClientId, IProtocolMessage Message);

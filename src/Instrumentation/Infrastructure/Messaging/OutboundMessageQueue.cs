using RealtimeDebugger.Protocol.Messages;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Messaging;

/// <summary>Message queue that connects the instrumented threads and the send loop.</summary>
/// <remarks>
/// A relay point so that the instrumented side only does a light enqueue and the sending side drains all at once.
/// The backpressure policy chosen is unbounded: the producer is at most a few messages per flush cycle (emitted only when connected;
/// when not connected, emit itself does not run), and as the consumer the same loop drains immediately afterwards. The backlog is naturally bounded to
/// the requeued messages on a send failure (the latest one cycle), and an explicit bound is not worth the complexity
/// (coding-standards-concurrency.md「バックプレッシャーの方針の記録」; re-evaluate bounding if measurement shows a problem).
/// </remarks>
internal sealed class OutboundMessageQueue
{
    private readonly ConcurrentQueue<IProtocolMessage> _queue = new ConcurrentQueue<IProtocolMessage>();

    public void Enqueue(IProtocolMessage message)
    {
        _queue.Enqueue(message);
    }

    /// <summary>Puts the messages that could not be sent back ahead of those now queued (keeps the sending order).</summary>
    /// <remarks>What another thread enqueues during the reordering goes after the returned messages or in among the rest (the additional announcement of a registration does not depend on order).</remarks>
    public void RequeueAtFront(IReadOnlyList<IProtocolMessage> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        var queued = DequeueAll();
        foreach (var message in messages)
        {
            _queue.Enqueue(message);
        }

        foreach (var message in queued)
        {
            _queue.Enqueue(message);
        }
    }

    public List<IProtocolMessage> DequeueAll()
    {
        var messages = new List<IProtocolMessage>();
        while (_queue.TryDequeue(out var message))
        {
            messages.Add(message);
        }
        return messages;
    }

    // ConcurrentQueue.Count involves walking segments, so use IsEmpty for the empty check.
    // Callers check IsEmpty before DequeueAll to avoid allocating a List when idle
    public bool IsEmpty => _queue.IsEmpty;
}

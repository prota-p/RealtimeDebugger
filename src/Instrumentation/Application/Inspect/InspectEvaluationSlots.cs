using System;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.Inspect;

/// <summary>Concurrency slots for Inspect evaluation (bounded admission). Requests that cannot get a slot are not put in a wait queue.</summary>
/// <remarks>
/// An acquired slot is returned by disposing the lease. The two-phase protocol "whoever acquires always returns"
/// is bound to the scope of the lease object and expressed in the type (multiple Dispose calls are a no-op).
/// </remarks>
internal sealed class InspectEvaluationSlots(int maxConcurrentEvaluations)
{
    private readonly int _maxConcurrentEvaluations = maxConcurrentEvaluations;
    private int _activeCount;

    /// <summary>Tries to acquire an execution slot. null if full (the caller returns EvaluationBusy immediately).</summary>
    public SlotLease? TryAcquire()
    {
        while (true)
        {
            var current = Volatile.Read(ref _activeCount);
            if (current >= _maxConcurrentEvaluations)
            {
                return null;
            }

            if (Interlocked.CompareExchange(ref _activeCount, current + 1, current) == current)
            {
                return new SlotLease(this);
            }
        }
    }

    private void Release() => Interlocked.Decrement(ref _activeCount);

    /// <summary>One acquired execution slot. Returned by Dispose.</summary>
    public sealed class SlotLease : IDisposable
    {
        private readonly InspectEvaluationSlots _slots;
        private int _disposed;

        internal SlotLease(InspectEvaluationSlots slots) => _slots = slots;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _slots.Release();
            }
        }
    }
}

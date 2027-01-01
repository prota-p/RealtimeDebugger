using System.Diagnostics.CodeAnalysis;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Fixed-capacity ring buffer. On overflow, evicts the oldest element and returns it. Elements can also be removed from the oldest side.</summary>
/// <remarks>
/// Kept generic so that Layer 1 / Layer 2 / screenshots and so on can be held by the same mechanism (recording.md「フライトレコーダー」).
/// The elements have the knowledge of the tick key, and this type is responsible only for "fixed capacity, appending, evicting the oldest, removing the oldest, enumerating oldest first".
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class RingBuffer<T> where T : class
{
    private readonly T?[] _slots;

    // Index of the oldest element. Removal advances it, so it is not necessarily 0 even when _count < Capacity.
    private int _head;
    private int _count;

    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _slots = capacity == 0 ? [] : new T?[capacity];
    }

    public int Capacity => _slots.Length;

    public int Count => _count;

    /// <summary>Adds an element and returns the oldest element evicted by capacity overflow (null if no overflow; capacity 0 evicts item itself immediately).</summary>
    public T? Add(T item)
    {
        if (_slots.Length == 0)
        {
            return item;
        }

        if (_count < _slots.Length)
        {
            _slots[(_head + _count) % _slots.Length] = item;
            _count++;
            return null;
        }

        var evicted = _slots[_head];
        _slots[_head] = item;
        _head = (_head + 1) % _slots.Length;
        return evicted;
    }

    public bool TryPeekOldest([MaybeNullWhen(false)] out T item)
    {
        if (_count == 0)
        {
            item = null;
            return false;
        }

        item = _slots[_head]!;
        return true;
    }

    /// <summary>Removes and returns the oldest element (false if empty).</summary>
    public bool TryRemoveOldest([MaybeNullWhen(false)] out T item)
    {
        if (_count == 0)
        {
            item = null;
            return false;
        }

        item = _slots[_head]!;
        _slots[_head] = null;
        _head = (_head + 1) % _slots.Length;
        _count--;
        return true;
    }


    public IEnumerable<T> EnumerateOldestFirst()
    {
        for (var i = 0; i < _count; i++)
        {
            yield return _slots[(_head + i) % _slots.Length]!;
        }
    }
}

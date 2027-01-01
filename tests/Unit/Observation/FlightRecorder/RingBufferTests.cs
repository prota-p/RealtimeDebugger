using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

public sealed class RingBufferTests
{
    [Fact]
    public void Add_ShouldEnumerateOldestFirstWithoutEviction_WhenBelowCapacity()
    {
        var ring = new RingBuffer<string>(capacity: 3);

        Assert.Null(ring.Add("a"));
        Assert.Null(ring.Add("b"));

        Assert.Equal(2, ring.Count);
        Assert.Equal(["a", "b"], ring.EnumerateOldestFirst());
    }

    [Fact]
    public void Add_ShouldEvictOldest_WhenCapacityIsExceeded()
    {
        var ring = new RingBuffer<string>(capacity: 2);
        ring.Add("a");
        ring.Add("b");

        var evicted = ring.Add("c");

        Assert.Equal("a", evicted);
        Assert.Equal(2, ring.Count);
        Assert.Equal(["b", "c"], ring.EnumerateOldestFirst());
    }

    [Fact]
    public void Add_ShouldEvictTheAddedItem_WhenCapacityIsZero()
    {
        var ring = new RingBuffer<string>(capacity: 0);

        Assert.Equal("a", ring.Add("a"));
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void TryRemoveOldest_ShouldReturnOldestAndShrink()
    {
        var ring = new RingBuffer<string>(capacity: 3);
        ring.Add("a");
        ring.Add("b");

        Assert.True(ring.TryRemoveOldest(out var removed));

        Assert.Equal("a", removed);
        Assert.Equal(1, ring.Count);
        Assert.Equal(["b"], ring.EnumerateOldestFirst());
        Assert.True(ring.TryPeekOldest(out var oldest));
        Assert.Equal("b", oldest);
    }

    [Fact]
    public void TryRemoveOldest_ShouldReturnFalse_WhenEmpty()
    {
        var ring = new RingBuffer<string>(capacity: 2);

        Assert.False(ring.TryRemoveOldest(out _));
        Assert.False(ring.TryPeekOldest(out _));
    }

    [Fact]
    public void Add_ShouldReuseFreedSlotsInOrder_AfterRemoveOldest()
    {
        var ring = new RingBuffer<string>(capacity: 3);
        ring.Add("a");
        ring.Add("b");
        ring.Add("c");
        ring.TryRemoveOldest(out _);

        // The free slot is on the oldest side, so the next add goes to the tail without an eviction, and the one after that evicts the oldest (b).
        Assert.Null(ring.Add("d"));
        Assert.Equal(["b", "c", "d"], ring.EnumerateOldestFirst());
        Assert.Equal("b", ring.Add("e"));
        Assert.Equal(["c", "d", "e"], ring.EnumerateOldestFirst());
    }
}

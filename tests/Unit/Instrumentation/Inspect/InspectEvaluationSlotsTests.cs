using RealtimeDebugger.Instrumentation.Application.Inspect;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Inspect;

/// <summary>Verifies the lease protocol of the execution slots (bounded admission) for Inspect evaluation.</summary>
public sealed class InspectEvaluationSlotsTests
{
    [Fact]
    public void TryAcquire_ShouldReturnNull_WhenAllSlotsAreHeld()
    {
        var slots = new InspectEvaluationSlots(2);

        Assert.NotNull(slots.TryAcquire());
        Assert.NotNull(slots.TryAcquire());
        Assert.Null(slots.TryAcquire());
    }

    [Fact]
    public void Dispose_ShouldReturnSlot()
    {
        var slots = new InspectEvaluationSlots(1);
        var lease = slots.TryAcquire();

        Assert.NotNull(lease);
        Assert.Null(slots.TryAcquire());

        lease.Dispose();
        Assert.NotNull(slots.TryAcquire());
    }

    [Fact]
    public void Dispose_ShouldNotReturnSlotTwice_WhenDisposedTwice()
    {
        var slots = new InspectEvaluationSlots(2);
        var lease = slots.TryAcquire()!;

        lease.Dispose();
        lease.Dispose();

        // If the slot were returned twice, a third slot could be acquired
        Assert.NotNull(slots.TryAcquire());
        Assert.NotNull(slots.TryAcquire());
        Assert.Null(slots.TryAcquire());
    }
}

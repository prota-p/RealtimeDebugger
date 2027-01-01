using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>A collector that accumulates wait events while draining the TraceEventBuffer, and treats the start of a wait as the signal that waiting began.</summary>
/// <remarks>
/// The negative check that "the waiter has not completed yet" does not prove that waiting began.
/// If the start of <c>Task.Run</c> is delayed and the release comes first, <c>Wait</c> finds no gate and passes through immediately without side effects,
/// so the test would pass even if waiting never began. Only a waiter that entered the gate records the start of a wait, so this is used as the proof of the beginning.
///
/// A test with several waiters must observe the starts of the expected number of waiters before releasing. One start does not stand in for the beginning of the remaining waiters.
/// </remarks>
internal sealed class WaitEventCollector
{
    private readonly TraceEventBuffer _eventBuffer;
    private readonly List<TraceEventRecord> _starts = [];
    private readonly List<TraceEventRecord> _ends = [];
    private int _returnedStartCount;
    private int _returnedEndCount;

    public WaitEventCollector(TraceEventBuffer eventBuffer) => _eventBuffer = eventBuffer;

    /// <summary>Waits until 1 start of a wait that has not been returned yet appears, and returns it.</summary>
    public TraceEventRecord WaitForStart() => WaitForStarts(1)[0];

    /// <summary>Waits until <paramref name="count"/> starts of waits that have not been returned yet appear, and returns them.</summary>
    public IReadOnlyList<TraceEventRecord> WaitForStarts(int count)
    {
        var required = _returnedStartCount + count;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    Drain();
                    return _starts.Count >= required;
                },
                UnitTimeouts.Hang),
            $"Expected {count} waiter(s) to start waiting at the gate but observed {_starts.Count - _returnedStartCount}.");

        var started = _starts.GetRange(_returnedStartCount, count);
        _returnedStartCount = required;
        return started;
    }

    /// <summary>Returns the observed ends of waits that have not been returned yet. Must be called after waiting for the waiter to complete (the end is recorded before Wait returns).</summary>
    public IReadOnlyList<TraceEventRecord> DrainEnds()
    {
        Drain();
        var ended = _ends.GetRange(_returnedEndCount, _ends.Count - _returnedEndCount);
        _returnedEndCount = _ends.Count;
        return ended;
    }

    private void Drain()
    {
        foreach (var record in _eventBuffer.DrainAll().Records)
        {
            switch (record.Kind)
            {
                case TraceEventKind.WaitStart:
                    _starts.Add(record);
                    break;
                case TraceEventKind.WaitEnd:
                    _ends.Add(record);
                    break;
            }
        }
    }
}

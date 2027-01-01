using System.Collections.Concurrent;

namespace MessagePumpApp;

/// <summary>
/// A debuggee that minimally reproduces a thread-affine execution environment (UI / game main thread).
/// The main thread pumps <see cref="PumpSynchronizationContext"/>; a background thread reads stdin and
/// posts the commands to the pump (only release, which unblocks a blocked pump, is handled directly by the thread that read it). Used as the subject of the Capture Context E2E
/// (Inspect evaluated on the pump thread, EvaluationTimedOut, EvaluationBusy).
/// </summary>
internal static class Program
{
    /// <summary>The limit that keeps the pump from staying blocked when the signal never comes. When the limit unblocks it, the output says so.</summary>
    private static readonly TimeSpan BlockReleaseLimit = TimeSpan.FromSeconds(60);

    private static readonly ManualResetEventSlim BlockRelease = new(false);

    static void Main()
    {
        var pump = new PumpSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(pump);
        Console.WriteLine("Hello");

        var stdinThread = new Thread(() => ReadCommandLoop(pump)) { IsBackground = true };
        stdinThread.Start();

        pump.Run();
    }

    private static void ReadCommandLoop(PumpSynchronizationContext pump)
    {
        while (true)
        {
            var command = Console.ReadLine();
            if (command is null || string.Equals(command, "exit", StringComparison.OrdinalIgnoreCase))
            {
                // Allow exit without waiting for the limit, even when asked to exit while blocked
                BlockRelease.Set();
                pump.Complete();
                return;
            }

            if (string.Equals(command, "release", StringComparison.OrdinalIgnoreCase))
            {
                // Do not queue the signal to the pump (the pump is blocked, so it would not run even if queued). The thread that read it sets it directly
                Console.WriteLine($"ReleaseReceived at {Now()}");
                BlockRelease.Set();
                continue;
            }

            pump.Post(_ => ExecuteCommand(command), null);
        }
    }

    /// <summary>Runs on the pump (main thread). A TraceHit of a statement here captures the context of the pump as its Capture Context.</summary>
    private static void ExecuteCommand(string command)
    {
        if (string.Equals(command, "trace", StringComparison.OrdinalIgnoreCase))
        {
            var payload = InspectPayload.Instance;
            var marker = payload.Marker;
            Console.WriteLine($"TraceCommandExecuted:{marker}");
            return;
        }

        if (string.Equals(command, "block-until-released", StringComparison.OrdinalIgnoreCase))
        {
            // A deterministic reproduction of a blocked main thread. Work posted while blocked (including the
            // callback of an Inspect evaluation) does not run until the release signal comes. The length of the block is not set by time,
            // so tests that check what happens while blocked do not depend on the speed of the machine
            BlockRelease.Reset();
            Console.WriteLine($"BlockStarted at {Now()}");
            if (!BlockRelease.Wait(BlockReleaseLimit))
            {
                Console.WriteLine($"BlockReleaseTimedOut at {Now()}");
            }

            Console.WriteLine($"BlockCompleted at {Now()}");
        }
    }

    /// <summary>The time in the same format as the instrumentation log (the console output of Serilog), so that the two can be read side by side in the raw text of a failure.</summary>
    private static string Now() => DateTime.Now.ToString("HH:mm:ss.fff");
}

/// <summary>
/// A minimal message pump whose single-threaded work queue is pumped by only one thread (the main thread).
/// On the pump thread, <see cref="SynchronizationContext.Current"/> is this context, which
/// creates thread affinity equivalent to Application.Run of WinForms.
/// </summary>
internal sealed class PumpSynchronizationContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // Discard posts after the pump has stopped (Complete). The debugger side treats this as a synchronous dispatch failure
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
        => throw new NotSupportedException("PumpSynchronizationContext は Post のみサポートする。");

    /// <summary>Call on the main thread. After <see cref="Complete"/>, drains the queue and returns.</summary>
    public void Run()
    {
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            callback(state);
        }
    }

    public void Complete() => _queue.CompleteAdding();
}

/// <summary>
/// The Inspect target of the Capture Context E2E. Created and captured on the pump thread;
/// provides proof of which thread evaluated it and detection that nothing runs late after a timeout.
/// </summary>
internal sealed class InspectPayload
{
    private static InspectPayload? _instance;
    private int _sideEffectCount;

    private InspectPayload() => PumpThreadId = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Created on the first access from the trace command (on the pump thread). The same object keeps being captured, without creating
    /// a new instance per TraceHit, so that the expected value of <see cref="SideEffectCount"/> does not
    /// depend on how many times the trace command was sent or how many TraceHits occurred.
    /// </summary>
    public static InspectPayload Instance => _instance ??= new InspectPayload();

    /// <summary>The managed thread id at creation (= the pump thread).</summary>
    public int PumpThreadId { get; }

    /// <summary>The thread id at the time of the get. Used as proof that Inspect was evaluated on the Capture Context (the pump thread).</summary>
    public int EvaluationThreadId => Environment.CurrentManagedThreadId;

    /// <summary>
    /// A side-effect counter that increases on every get (it returns the current value, then increases). Used to detect that a
    /// cancelled callback does not run user code (the getter) late after a timeout.
    /// </summary>
    public int SideEffectCount => _sideEffectCount++;

    /// <summary>A harmless property for detecting a TraceHit (read by the statement used for capture).</summary>
    public string Marker { get; } = "pump-payload";

    /// <summary>Returns a fixed string so that formatting the summary of a TraceHit (ToString) does not touch <see cref="SideEffectCount"/>.</summary>
    public override string ToString() => "InspectPayload(MessagePumpApp)";
}

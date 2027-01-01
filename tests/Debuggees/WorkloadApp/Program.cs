namespace WorkloadApp;

internal class Program
{
    static void Main()
    {
        Console.WriteLine("Hello");
        WorkloadLibrary.Class1.Add(1, 2);

        while (true)
        {
            var command = Console.ReadLine();
            if (command == null)
            {
                break;
            }

            if (string.Equals(command, "exit", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (string.Equals(command, "trace", StringComparison.OrdinalIgnoreCase))
            {
                // A reference type for the Inspect E2E. The trace call is inserted before the statement, so
                // payload is captured by the TraceHits from the next statement on.
                var payload = new InspectPayload(42, "hello-inspect");
                var result = WorkloadLibrary.Class1.Add(payload.Count, 4);
                Console.WriteLine($"TraceCommandExecuted:{result}");
            }

            if (string.Equals(command, "delayed", StringComparison.OrdinalIgnoreCase))
            {
                // For the E2E of changing Locals: the Locals of the TraceHit change from declared only (unassigned) → after the assignment
                int delayedValue;
                Console.WriteLine("BeforeDelayedAssignment");
                delayedValue = 123;
                Console.WriteLine($"AfterDelayedAssignment:{delayedValue}");
            }

            if (string.Equals(command, "async", StringComparison.OrdinalIgnoreCase))
            {
                // For the Execution Node E2E: the node of a state machine (async) stays the same node across a wait
                var later = WorkloadLibrary.Class1.AddLaterAsync(1, 2).GetAwaiter().GetResult();
                Console.WriteLine($"AsyncCommandExecuted:{later}");
            }

            if (string.Equals(command, "loop", StringComparison.OrdinalIgnoreCase))
            {
                // For the Execution Node E2E: loop iterations become nodes (2 outer iterations × 3 inner iterations)
                var grid = WorkloadLibrary.Class1.SumGrid(2, 3);
                Console.WriteLine($"LoopCommandExecuted:{grid}");
            }

            if (string.Equals(command, "asyncloop", StringComparison.OrdinalIgnoreCase))
            {
                // For the Execution Node E2E: iterations of a loop that spans waits become nodes (3 iterations)
                var summed = WorkloadLibrary.Class1.SumLaterAsync(3).GetAwaiter().GetResult();
                Console.WriteLine($"AsyncLoopCommandExecuted:{summed}");
            }

            if (string.Equals(command, "iteratorloop", StringComparison.OrdinalIgnoreCase))
            {
                // For the Execution Node E2E: the node of an iterator driven by foreach attaches outside the loop (3 iterations)
                var picked = WorkloadLibrary.Class1.SumEach(3);
                Console.WriteLine($"IteratorLoopCommandExecuted:{picked}");
            }

            if (string.Equals(command, "record", StringComparison.OrdinalIgnoreCase))
            {
                // For the positional record E2E: only the primary ctor and the getters that are read (Name, Role) run (the copy ctor and the getter of Id do not run)
                var member = new Member(Guid.NewGuid(), "rtd", "Admin");
                Console.WriteLine($"RecordCommandExecuted:{member.Name}:{member.Role}");
            }
        }
    }
}

/// <summary>For verifying the Inspect E2E. Has primitive / string / null properties.</summary>
internal sealed class InspectPayload
{
    public InspectPayload(int count, string message)
    {
        Count = count;
        Message = message;
        Detail = new PayloadDetail("deep-" + message);
        Cells = new Dictionary<GridKey, string>
        {
            [new GridKey(1, 2)] = "cell-1-2"
        };
    }

    public int Count { get; }

    public string Message { get; }

    public string? Note { get; }

    /// <summary>For the E2E of multi-level expressions (payload.Detail.Message).</summary>
    public PayloadDetail Detail { get; }

    /// <summary>For the E2E of composite-key indexer expressions (payload.Cells[new WorkloadApp.GridKey(1, 2)]).</summary>
    public Dictionary<GridKey, string> Cells { get; }

    /// <summary>For the E2E of Inspect on sequences (<c>payload.Collections.Numbers</c> and others).</summary>
    public WorkloadCollections Collections { get; } = new();

    public override string ToString() => $"InspectPayload(Count={Count})";
}

/// <summary>The nested object for the E2E of multi-level expressions.</summary>
internal sealed class PayloadDetail
{
    public PayloadDetail(string message)
    {
        Message = message;
    }

    public string Message { get; }

    public override string ToString() => $"PayloadDetail(Message={Message})";
}

/// <summary>The composite key for the composite-key indexer E2E. In an expression it is written <c>new WorkloadApp.GridKey(1, 2)</c>.</summary>
internal readonly record struct GridKey(int Row, int Column);

/// <summary>A positional record (one parameter per line). A single declaration produces the primary ctor, copy ctor, getters, and inits.</summary>
internal sealed record Member(
    Guid Id,
    string Name,
    string Role);

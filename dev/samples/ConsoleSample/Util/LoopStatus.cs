namespace ConsoleSample.Util;

/// <summary>
/// Reference type for checking that Inspect works. Has primitive / string / null properties, plus nested reference types (Detail → Owner) and a collection.
/// The Watch Expression `status` records down to depth 1 (Iteration / Message / Note / a summary of Detail), so the contents of Detail are first visible through Inspect (live) when ▸ is pressed in Values.
/// </summary>
internal class LoopStatus
{
    public LoopStatus(int iteration, string message)
    {
        Iteration = iteration;
        Message = message;
        Detail = new LoopDetail(iteration);
    }

    public int Iteration { get; }

    public string Message { get; }

    public string? Note { get; }

    /// <summary>Nested reference type. An example of digging with Inspect: `status.Detail` → `status.Detail.Owner`.</summary>
    public LoopDetail Detail { get; }

    public override string ToString() => $"LoopStatus(Iteration={Iteration})";
}

internal class LoopDetail
{
    public LoopDetail(int iteration)
    {
        Elapsed = TimeSpan.FromMilliseconds(iteration * 3000L);
        Tags = ["loop", iteration % 2 == 0 ? "even" : "odd", $"#{iteration}"];
        Owner = new LoopOwner("worker-" + iteration % 3, iteration);
        Payload = new LoopPayload(iteration % 2 == 0 ? "even" : "odd", Owner);
    }

    public TimeSpan Elapsed { get; }

    /// <summary>Collection. The elements are inspected one at a time with an index expression (`status.Detail.Tags[1]`).</summary>
    public List<string> Tags { get; }

    public LoopOwner Owner { get; }

    /// <summary>
    /// The static type is object and the actual object is a LoopPayload. The expansion shows the members of the actual object, and child expressions are built by casting the parent
    /// (`((ConsoleSample.Util.LoopPayload)status.Detail.Payload).Owner`). The Owner beyond it can be dug into in the same way.
    /// </summary>
    public object Payload { get; }

    public override string ToString() => $"LoopDetail(Tags={Tags.Count})";
}

internal class LoopPayload
{
    public LoopPayload(string parity, LoopOwner owner)
    {
        Parity = parity;
        Owner = owner;
    }

    public string Parity { get; }

    public LoopOwner Owner { get; }

    public override string ToString() => $"LoopPayload({Parity})";
}

internal class LoopOwner
{
    public LoopOwner(string name, int id)
    {
        Name = name;
        Id = id;
    }

    public string Name { get; }

    public int Id { get; }

    public override string ToString() => Name;
}

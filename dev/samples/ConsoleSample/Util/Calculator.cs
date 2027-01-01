using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ConsoleSample.Util;

/// <summary>For checking that Inspect works. `calc` in Locals is only a summary (ToString), so pressing ▸ in Values shows LastResult / History through Inspect (live).</summary>
internal class Calculator
{
    public int LastResult { get; private set; }

    public List<int> History { get; } = [];

    // For checking that Inspect of sequences works: a sequence of more than 100 items, a sequence without a count, a sequence without an indexer, a string of more than 256 characters.
    public List<int> Samples { get; } = [.. Enumerable.Range(0, 2340)];

    public IEnumerable<int> Evens => History.Where(value => value % 2 == 0);

    public HashSet<string> Tags { get; } = ["slow", "retry"];

    public string Report { get; } = string.Join(",", Enumerable.Range(1001, 60).Select(id => $"{{\"id\":{id},\"note\":\"deliver after 18:00\"}}"));

    public int Add(int a, int b)
    {
        return Remember(a + b);
    }
    public int Subtract(int a, int b)
    {
        return Remember(a - b);
    }
    public int Multiply(int a, int b)
    {
        return Remember(a * b);
    }

    private int Remember(int result)
    {
        LastResult = result;
        History.Add(result);
        if (History.Count > 10)
        {
            History.RemoveAt(0);
        }

        return result;
    }

    public override string ToString() => $"Calculator(LastResult={LastResult}, History={History.Count})";
}

using StateMachineAsyncLibrary;

namespace RuntimeAsyncApp;

/// <summary>
/// Concurrent calls each repeat suspension and resumption. Every call has the argument tag (with the round number), so the call can be told from the values of a hit.
/// </summary>
/// <remarks>
/// a, b: Outer → Middle → Inner (Inner suspends inside a loop. Middle does not suspend by itself, so a suspension of Inner suspends all 3 levels together).
/// s: receives a Task, then awaits it. m: goes through a state machine async (the library) and back into a runtime async callback.
/// e: the awaited Task ends with an exception (the resumption exits with the exception), and a method is called inside the catch.
/// </remarks>
internal static class Calls
{
    public static async Task RoundAsync(int round)
    {
        var tags = new[] { $"a{round}", $"b{round}", $"s{round}", $"m{round}", $"e{round}" };
        await Task.WhenAll(Outer(tags[0]), Outer(tags[1]), Split(tags[2]), Mixed(tags[3]), Catching(tags[4]));
    }

    private static async Task Catching(string tag)
    {
        var total = 0;
        try
        {
            total = await Faulty(tag);
        }
        catch (InvalidOperationException)
        {
            total = Twice(tag, tag.Length);
        }

        Console.WriteLine($"Catching:{tag}:{total}");
    }

    private static async Task<int> Faulty(string tag)
    {
        await Task.Delay(1);
        throw new InvalidOperationException(tag);
    }

    private static async Task Outer(string tag)
    {
        var total = await Middle(tag);
        var doubled = Twice(tag, total);
        Console.WriteLine($"Outer:{tag}:{doubled}");
    }

    private static async Task<int> Middle(string tag)
    {
        return await Inner(tag);
    }

    private static async Task<int> Inner(string tag)
    {
        var total = 0;
        for (var i = 0; i < 2; i++)
        {
            await Task.Delay(1);
            total += i;
        }

        return total;
    }

    private static async Task Split(string tag)
    {
        var task = Inner(tag);
        var between = tag.Length;
        var total = await task;
        Console.WriteLine($"Split:{tag}:{total + between}");
    }

    private static async Task Mixed(string tag)
    {
        var total = await StateMachineCalls.CallBackAsync(tag, Leaf);
        Console.WriteLine($"Mixed:{tag}:{total}");
    }

    private static async Task<int> Leaf(string tag)
    {
        await Task.Delay(1);
        return tag.Length;
    }

    private static int Twice(string tag, int total)
    {
        var doubled = total * 2;
        return doubled;
    }
}

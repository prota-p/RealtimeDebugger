namespace RuntimeAsyncApp;

/// <summary>
/// A call that keeps waiting. <see cref="Start"/> starts it only once, and every <see cref="Tick"/> advances it by 1 iteration (resumes it).
/// Shows whether a call already running before a Tracepoint is placed becomes a node from the first resumption after it is placed.
/// </summary>
internal static class Waiting
{
    private static readonly SemaphoreSlim Signal = new(0);
    private static Task? s_running;

    public static void Start()
    {
        s_running ??= RunAsync();
        Console.WriteLine("WaitingStarted");
    }

    public static void Tick() => Signal.Release();

    private static async Task RunAsync()
    {
        var step = 0;
        while (true)
        {
            await Signal.WaitAsync();
            step++;
            Child(step);
        }
    }

    private static int Child(int step)
    {
        var doubled = step * 2;
        return doubled;
    }
}

// The runtime async debuggee. trace on stdin runs 1 round (each round advances the number, which goes into tag, the mark of a call).
// waiting starts a call that keeps waiting, and tick advances it by 1 iteration
using RuntimeAsyncApp;

Console.WriteLine("Hello");
var round = 0;
while (true)
{
    var command = Console.ReadLine();
    if (command == null || string.Equals(command, "exit", StringComparison.OrdinalIgnoreCase))
    {
        return;
    }

    if (string.Equals(command, "trace", StringComparison.OrdinalIgnoreCase))
    {
        round++;
        await Calls.RoundAsync(round);
        Console.WriteLine("TraceCommandExecuted:" + round);
    }
    else if (string.Equals(command, "waiting", StringComparison.OrdinalIgnoreCase))
    {
        Waiting.Start();
    }
    else if (string.Equals(command, "tick", StringComparison.OrdinalIgnoreCase))
    {
        Waiting.Tick();
    }
}

using RealtimeDebugger.Tests.Harness.Browser;

var port = 9222;

var portIndex = Array.IndexOf(args, "--port");
if (portIndex >= 0 && portIndex + 1 < args.Length)
{
    port = int.Parse(args[portIndex + 1]);
    args = [.. args.Where((_, index) => index != portIndex && index != portIndex + 1)];
}

// How to select a tab (page): a string contained in the URL. Used to operate multiple tabs separately (e.g. open them with ?tab=a / ?tab=b).
string? tab = null;
var tabIndex = Array.IndexOf(args, "--tab");
if (tabIndex >= 0 && tabIndex + 1 < args.Length)
{
    tab = args[tabIndex + 1];
    args = [.. args.Where((_, index) => index != tabIndex && index != tabIndex + 1)];
}

if (args.Length == 0)
{
    Console.Error.WriteLine(
        """
        usage: UiProbe [--port <n>] [--tab <url substring>] <command>
          eval  <js expression>
          click <css selector>
          click-when <js condition> <css selector> [timeout seconds] [--before <js>]
          drag  <css selector> <dx> <dy>
          shot  <output.png> [--size <W>x<H>] [--scale <n>] [--when <js condition> [--timeout <seconds>]] [--clip <css selector>] [--mark <css selector>]...
          measure [seconds] [--click <css selector>] [--process <name>]
        """);

    return 1;
}

if (args[0] == "measure")
{
    // It connects per tab, so it is separate from the other commands, which hold one connection
    return await Measure.RunAsync(port, args);
}

await using var client = await CdpClient.ConnectAsync(port, tab);

switch (args[0])
{
    case "eval":
        Console.WriteLine(await client.EvaluateAsync(args[1]) ?? "(null)");
        break;

    case "click":
        await client.ClickAsync(args[1]);
        Console.WriteLine($"clicked {args[1]}");
        break;

    case "click-when":
    {
        // Performs a real click the moment the condition becomes true (aims for a window of tens of ms; starting once per attempt would not make it in time)
        // --before <js>: runs the operation that opens the window (such as opening a file) right before, on the same connection as the polling (so that the window does not pass during process startup)
        var beforeIndex = Array.IndexOf(args, "--before");
        if (beforeIndex >= 0 && beforeIndex + 1 < args.Length)
        {
            var before = args[beforeIndex + 1];
            args = [.. args.Where((_, index) => index != beforeIndex && index != beforeIndex + 1)];
            await client.EvaluateAsync(before);
        }

        var timeout = TimeSpan.FromSeconds(args.Length > 3 ? double.Parse(args[3]) : 10);
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (await client.EvaluateAsync(args[1]) is not ("true" or "True"))
        {
            if (started.Elapsed > timeout)
            {
                Console.Error.WriteLine($"condition not met within {timeout.TotalSeconds} s: {args[1]}");
                return 2;
            }
        }

        var met = started.ElapsedMilliseconds;
        await client.ClickAsync(args[2]);
        Console.WriteLine($"clicked {args[2]} (condition met after {met} ms, clicked after {started.ElapsedMilliseconds} ms)");
        break;
    }

    case "drag":
        await client.DragAsync(args[1], double.Parse(args[2]), double.Parse(args[3]));
        Console.WriteLine($"dragged {args[1]} ({args[2]}, {args[3]})");
        break;

    case "shot":
        return await Shot.RunAsync(client, args);

    default:
        Console.Error.WriteLine($"unknown command: {args[0]}");
        return 1;
}

return 0;

using System.Diagnostics;
using System.Globalization;
using RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// Measures UI performance. Sets the same observation on all open tabs, measures for the given number of seconds, and outputs a table.
/// </summary>
/// <remarks>
/// <para>
/// What is measured (per tab): the count and interval of DOM updates (MutationObserver callbacks = the number of times a render diff was applied),
/// the tick lag ("current time − time of that tick" at the moment the tick in the status bar changed; the tick time is the debuggee's clock, so they can be compared on the same PC),
/// and the received WebSocket frames (SignalR of Blazor Server).
/// If the process name of the host is given, the CPU time during that period is also output.
/// </para>
/// <para>The tick in the status bar appears only when there is a focused run, so select a file in each tab with <c>--click</c> before measuring.</para>
/// </remarks>
internal static class Measure
{
    public static async Task<int> RunAsync(int port, string[] args)
    {
        var seconds = 20;
        string? click = null;
        string? processName = null;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--click":
                    click = args[++i];
                    break;
                case "--process":
                    processName = args[++i];
                    break;
                default:
                    seconds = int.Parse(args[i], CultureInfo.InvariantCulture);
                    break;
            }
        }

        var targets = (await CdpClient.ListPageTargetsAsync(port))
            // Exclude the browser's own pages (chrome://, etc.)
            .Where(target => target.Url.StartsWith("http", StringComparison.Ordinal))
            .ToList();
        if (targets.Count == 0)
        {
            Console.Error.WriteLine("no page targets");
            return 1;
        }

        foreach (var target in targets)
        {
            await using var client = await CdpClient.ConnectToTargetAsync(target.WebSocketDebuggerUrl);
            if (click != null)
            {
                await client.ClickAsync(click);
            }

            if (!await UiActivityProbe.StartAsync(client))
            {
                Console.Error.WriteLine($"could not install the observer: {target.Url}");
                return 1;
            }
        }

        var cpuBefore = CpuTime(processName);
        var clock = Stopwatch.StartNew();

        // Receiving events occupies the connection, so wait in parallel with a separate connection per tab.
        var frames = await Task.WhenAll(targets.Select(async target =>
        {
            await using var client = await CdpClient.ConnectToTargetAsync(target.WebSocketDebuggerUrl);
            await client.EnableAsync("Network");
            return await client.CollectEventsAsync("Network.webSocketFrameReceived", TimeSpan.FromSeconds(seconds));
        }));

        var elapsed = clock.Elapsed.TotalSeconds;
        var cpuAfter = CpuTime(processName);

        Console.WriteLine($"tabs: {targets.Count}, window: {elapsed:F1}s");
        Console.WriteLine("tab | DOM batches/s | interval p50/p95 ms | tick lag p50/p95/max ms | ws frames/s | ws KB/s | ws bytes/frame p50/max");
        for (var i = 0; i < targets.Count; i++)
        {
            await using var client = await CdpClient.ConnectToTargetAsync(targets[i].WebSocketDebuggerUrl);
            var activity = await UiActivityProbe.ReadAsync(client);
            var (batches, intervals, lags) = (activity.DomBatches, activity.IntervalsMs, activity.TickLagsMs);
            var frameBytes = frames[i]
                .Select(frame => (double)(frame.GetProperty("response").GetProperty("payloadData").GetString()?.Length ?? 0))
                .ToList();

            Console.WriteLine(
                $"{i + 1} | {batches / elapsed:F1} | {Percentile(intervals, 50):F0}/{Percentile(intervals, 95):F0} | "
                + $"{Percentile(lags, 50):F0}/{Percentile(lags, 95):F0}/{(lags.Count == 0 ? 0 : lags.Max()):F0} | "
                + $"{frameBytes.Count / elapsed:F1} | {frameBytes.Sum() / 1024 / elapsed:F1} | "
                + $"{Percentile(frameBytes, 50):F0}/{(frameBytes.Count == 0 ? 0 : frameBytes.Max()):F0}");
        }

        if (cpuBefore is { } before && cpuAfter is { } after)
        {
            Console.WriteLine($"process {processName}: CPU {(after - before).TotalSeconds / elapsed * 100:F1}% of one core");
        }

        return 0;
    }

    private static TimeSpan? CpuTime(string? processName)
    {
        if (processName == null)
        {
            return null;
        }

        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length == 0 ? null : processes.Aggregate(TimeSpan.Zero, (sum, process) => sum + process.TotalProcessorTime);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static double Percentile(IReadOnlyList<double> values, int percentile) => UiActivity.Percentile(values, percentile);
}

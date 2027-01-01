using System.Globalization;
using System.Text.Json;
using RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// Captures the screen. <c>--clip</c> cuts out only one element (such as a pane), and <c>--mark</c> overlays red frames and numbers on the points of attention (used for figures in materials and guides).
/// The frames are an overlay added to the page only while capturing, and are removed when done (the product's DOM is not changed).
/// </summary>
internal static class Shot
{
    private const int DefaultWidth = 1400;
    private const int DefaultHeight = 900;

    /// <summary>Margin (px) to leave outside the clip. Keeps the numbers placed on the corners of the frames from being cut off.</summary>
    private const int ClipMargin = 14;

    public static async Task<int> RunAsync(CdpClient client, string[] args)
    {
        string? clipSelector = null;
        List<string> marks = [];
        string? output = null;
        var (width, height) = (DefaultWidth, DefaultHeight);
        var scale = 1.0;
        string? when = null;
        var timeout = TimeSpan.FromSeconds(10);
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--size" when index + 1 < args.Length:
                {
                    var parts = args[++index].Split('x');
                    (width, height) = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
                    break;
                }

                case "--when" when index + 1 < args.Length:
                    when = args[++index];
                    break;
                case "--timeout" when index + 1 < args.Length:
                    timeout = TimeSpan.FromSeconds(double.Parse(args[++index], CultureInfo.InvariantCulture));
                    break;
                case "--scale" when index + 1 < args.Length:
                    scale = double.Parse(args[++index], CultureInfo.InvariantCulture);
                    break;
                case "--clip" when index + 1 < args.Length:
                    clipSelector = args[++index];
                    break;
                case "--mark" when index + 1 < args.Length:
                    marks.Add(args[++index]);
                    break;
                default:
                    output = args[index];
                    break;
            }
        }

        if (output is null)
        {
            Console.Error.WriteLine("usage: shot <output.png> [--size <W>x<H>] [--scale <n>] [--when <js condition> [--timeout <seconds>]] [--clip <css selector>] [--mark <css selector>]...");
            return 1;
        }

        // Set the same viewport as when capturing before measuring (if the viewport changes, the layout changes and the measured positions shift)
        await client.SetViewportAsync(width, height);

        if (when is not null)
        {
            // Capture the moment the condition becomes true (aims for a display that appears for only tens of ms; starting once per attempt would not make it in time)
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (await client.EvaluateAsync(when) is not ("true" or "True"))
            {
                if (started.Elapsed > timeout)
                {
                    Console.Error.WriteLine($"condition not met within {timeout.TotalSeconds} s: {when}");
                    return 2;
                }
            }
        }

        var placed = await client.EvaluateAsync(PlaceScript(clipSelector, marks)) ?? "{}";
        try
        {
            using var result = JsonDocument.Parse(placed);
            if (result.RootElement.TryGetProperty("missing", out var missing))
            {
                Console.Error.WriteLine($"no element matches: {missing.GetString()}");
                return 2;
            }

            (double X, double Y, double Width, double Height)? clip = null;
            if (result.RootElement.TryGetProperty("clip", out var area))
            {
                clip = (area[0].GetDouble(), area[1].GetDouble(), area[2].GetDouble(), area[3].GetDouble());
            }

            await File.WriteAllBytesAsync(output, await client.CaptureScreenshotAsync(width, height, clip, scale));
        }
        finally
        {
            await client.EvaluateAsync("document.getElementById('uiprobe-marks')?.remove()");
        }

        Console.WriteLine(when is null ? $"saved {output}" : $"saved {output} (at {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} unix ms)");
        return 0;
    }

    /// <summary>JS that overlays the frames and returns the area to clip. The selectors are embedded as JSON strings (so that quotes can be written as is).</summary>
    private static string PlaceScript(string? clipSelector, IReadOnlyList<string> marks) =>
        $$"""
        (() => {
            const clipSelector = {{JsonSerializer.Serialize(clipSelector)}};
            const marks = {{JsonSerializer.Serialize(marks)}};
            const margin = {{ClipMargin.ToString(CultureInfo.InvariantCulture)}};
            document.getElementById('uiprobe-marks')?.remove();
            const layer = document.createElement('div');
            layer.id = 'uiprobe-marks';
            layer.style.cssText = 'position:fixed;inset:0;z-index:2147483647;pointer-events:none';
            for (let index = 0; index < marks.length; index++) {
                const [selector, side] = marks[index].split(' >> ');
                const target = document.querySelector(selector);
                if (!target) return JSON.stringify({ missing: selector });
                const rect = target.getBoundingClientRect();
                const frame = document.createElement('div');
                frame.style.cssText = 'position:absolute;box-sizing:border-box;border:2px solid #e5484d;border-radius:3px;'
                    + `left:${rect.left - 3}px;top:${rect.top - 3}px;width:${rect.width + 6}px;height:${rect.height + 6}px`;
                const badge = document.createElement('div');
                badge.textContent = String(index + 1);
                const place = {
                    top: 'left:calc(50% - 9px);top:-20px',
                    bottom: 'left:calc(50% - 9px);bottom:-20px',
                    left: 'left:-20px;top:calc(50% - 9px)',
                    right: 'right:-20px;top:calc(50% - 9px)',
                }[side] ?? 'left:-11px;top:-11px';
                badge.style.cssText = `position:absolute;${place};width:18px;height:18px;border-radius:9px;`
                    + 'background:#e5484d;color:#fff;font:bold 12px/18px sans-serif;text-align:center';
                frame.appendChild(badge);
                layer.appendChild(frame);
            }
            document.body.appendChild(layer);
            if (!clipSelector) return '{}';
            const pane = document.querySelector(clipSelector);
            if (!pane) return JSON.stringify({ missing: clipSelector });
            const area = pane.getBoundingClientRect();
            const left = Math.max(0, area.left - margin);
            const top = Math.max(0, area.top - margin);
            const right = Math.min(window.innerWidth, area.right + margin);
            const bottom = Math.min(window.innerHeight, area.bottom + margin);
            return JSON.stringify({ clip: [left, top, right - left, bottom - top] });
        })()
        """;
}

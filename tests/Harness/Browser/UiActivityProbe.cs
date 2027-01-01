using System.Text.Json;

namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>What a tab of the debugger UI did while it was watched.</summary>
/// <param name="DomBatches">The number of DOM updates (MutationObserver callbacks = the number of times a render diff was applied).</param>
/// <param name="IntervalsMs">The intervals between the DOM updates.</param>
/// <param name="TickLagsMs">
/// "Current time − time of that tick" at each moment the tick in the status bar changed. The tick time is the debuggee's clock, so the two compare only on the same PC.
/// </param>
public sealed record UiActivity(int DomBatches, IReadOnlyList<double> IntervalsMs, IReadOnlyList<double> TickLagsMs)
{
    /// <summary>The value at the percentile (0 for an empty sequence).</summary>
    public static double Percentile(IReadOnlyList<double> values, int percentile)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(percentile / 100.0 * sorted.Count) - 1)];
    }
}

/// <summary>
/// Watches how often a tab of the debugger UI updates and how far the tick it shows is behind (UI performance, and whether it degrades over time).
/// </summary>
/// <remarks>The tick in the status bar appears only when there is a focused run, so select a place in the tab before watching.</remarks>
public static class UiActivityProbe
{
    private const string InstallScript =
        """
        (() => {
            // Disconnect the previous observer: left in place, watching the same tab again would count twice
            window.__rtdMeasure?.observer?.disconnect();
            const m = window.__rtdMeasure = { batches: [], lags: [], lastTick: null };
            m.observer = new MutationObserver(() => {
                m.batches.push(performance.now());
                const el = document.querySelector('[data-focus-tick-at]');
                if (el && el.dataset.focusTick !== m.lastTick) {
                    m.lastTick = el.dataset.focusTick;
                    m.lags.push(Date.now() - Number(el.dataset.focusTickAt));
                }
            });
            m.observer.observe(document.body, { subtree: true, childList: true, attributes: true, characterData: true });
            return 'installed';
        })()
        """;

    private const string ReadScript =
        """
        (() => {
            const m = window.__rtdMeasure;
            const intervals = m.batches.slice(1).map((t, i) => t - m.batches[i]);
            return JSON.stringify({ batches: m.batches.length, intervals, lags: m.lags });
        })()
        """;

    /// <summary>Starts watching the tab (from zero; a watch started before is dropped). False if the page did not take it.</summary>
    public static async Task<bool> StartAsync(CdpClient client, CancellationToken cancellationToken = default) =>
        await client.EvaluateAsync(InstallScript, cancellationToken) == "installed";

    /// <summary>What happened since <see cref="StartAsync"/>.</summary>
    public static async Task<UiActivity> ReadAsync(CdpClient client, CancellationToken cancellationToken = default)
    {
        using var page = JsonDocument.Parse(await client.EvaluateAsync(ReadScript, cancellationToken) ?? "{}");
        return new UiActivity(
            page.RootElement.GetProperty("batches").GetInt32(),
            Values(page.RootElement.GetProperty("intervals")),
            Values(page.RootElement.GetProperty("lags")));
    }

    private static List<double> Values(JsonElement array) => [.. array.EnumerateArray().Select(value => value.GetDouble())];
}

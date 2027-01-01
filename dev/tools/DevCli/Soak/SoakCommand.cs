using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RealtimeDebugger.DevCli.Debugger;
using RealtimeDebugger.Tests.Harness.Browser;

namespace RealtimeDebugger.DevCli.Soak;

/// <summary>
/// <c>soak</c>: runs the debugger under a steady load for a while and checks that its UI does not degrade as the records fill their limits.
/// </summary>
/// <remarks>
/// <para>
/// Starts the debugger with the load sample and a headless browser, records every statement of the sample (only an expression, so that as many trace events as possible are retained),
/// and samples at a fixed interval: how often the UI updates, how far the tick it shows is behind, and the CPU and memory of the debugger.
/// The samples go to <c>artifacts/soak/</c>. Problems of this kind appear only after minutes, so no ordinary test finds them.
/// </para>
/// <para>The observation set it makes is removed at the end, and the current set is put back.</para>
/// </remarks>
internal static class SoakCommand
{
    private const string SetId = "soak";
    private const string SampleFile = "Actor.cs";
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RunLimit = TimeSpan.FromSeconds(60);

    // What "not degraded" means for one sample. The UI is told of a tick 10 times a second: a healthy tab updates far more often than once a second and shows a tick well under a second old.
    private const double MinDomUpdatesPerSecond = 5;
    private const double MaxTickLagMs = 1000;

    // The working set may still grow while the records fill. After that it must level off: the last quarter against the quarter before it.
    private const double MaxLateMemoryGrowth = 1.2;

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        if (SoakOptions.Parse(args) is not { } options)
        {
            return 2;
        }

        var debugger = new DebuggerOptions(Debuggee: "load", Cdp: true, Headless: true, Launch: true, Stop: false);
        return await DebuggerCommand.RunAsync(repositoryRoot, debugger, session => DriveAsync(repositoryRoot, options, session));
    }

    private static async Task<int> DriveAsync(string repositoryRoot, SoakOptions options, DebuggerCommand.DebuggerSession session)
    {
        var stop = session.StopRequested;
        using var http = new HttpClient { BaseAddress = session.AccessToken.ControlApiBaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken.Token);

        var (runId, project) = await WaitForRunAsync(http, stop);
        var previousSet = await CurrentSetAsync(http, stop);
        try
        {
            var focusLink = await PlaceRowsAsync(http, runId, project, stop);
            await using var tab = await CdpClient.ConnectAsync(session.CdpPort, stop);

            // The tick in the status bar, which the lag is read from, appears only with a focused place.
            await tab.NavigateAsync(focusLink, stop);
            await tab.WaitForAsync("String(!!document.querySelector('[data-focus-tick-at]'))", value => value == "true", stop);
            if (options.Order == "time")
            {
                await tab.ClickAsync("[data-order-toggle=time]", stop);
            }

            var samples = await SampleAsync(repositoryRoot, options, session, http, tab);
            return Report(samples);
        }
        finally
        {
            // Even when stopped halfway: the set is the developer's configuration file, which outlives this run.
            await PutAsync(http, "api/config/observation/current-set", $$"""{"setId":"{{previousSet}}"}""", CancellationToken.None);
            using var _ = await http.DeleteAsync($"api/config/observation/sets/{SetId}", CancellationToken.None);

            // The debugger writes the configuration a moment after a change, and is killed when this returns: ask it to stop, so that it writes first.
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var shutdown = await http.PostAsync("api/shutdown", body, CancellationToken.None);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await session.Debugger.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("== the debugger did not stop in 10s; the set 'soak' may remain in .rtd/config");
            }
        }
    }

    private static async Task<(string RunId, string Project)> WaitForRunAsync(HttpClient http, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < RunLimit)
        {
            using var runs = await GetAsync(http, "api/runs", stop);
            foreach (var run in runs.RootElement.GetProperty("runs").EnumerateArray())
            {
                if (run.GetProperty("usage").ValueKind == JsonValueKind.Object && run.GetProperty("projects").GetArrayLength() > 0)
                {
                    return (run.GetProperty("runId").GetString()!, run.GetProperty("projects")[0].GetProperty("projectStableKey").GetString()!);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), stop);
        }

        throw new InvalidOperationException("the load sample did not connect to the debugger (see artifacts/run-debugger/debuggee.log)");
    }

    private static async Task<string> CurrentSetAsync(HttpClient http, CancellationToken stop)
    {
        using var configuration = await GetAsync(http, "api/config/observation", stop);
        return configuration.RootElement.TryGetProperty("currentSet", out var current) && current.ValueKind == JsonValueKind.String
            ? current.GetString()!
            : "default";
    }

    /// <summary>Makes the set, puts a recording row on every statement of the sample file, and makes it the current set. Returns the link that focuses one of the statements.</summary>
    private static async Task<string> PlaceRowsAsync(HttpClient http, string runId, string project, CancellationToken stop)
    {
        var projectPath = Uri.EscapeDataString(project);
        await PutAsync(http, $"api/config/observation/sets/{SetId}", """{"name":"soak"}""", stop);
        using var listed = await GetAsync(http, $"api/runs/{runId}/projects/{projectPath}/statements?file={SampleFile}&line=1-1000", stop);

        // Members the compiler makes for a record share one position, and rows on the same position are rejected as duplicates: leave those positions out.
        var statements = listed.RootElement.GetProperty("statements").EnumerateArray()
            .GroupBy(statement => (statement.GetProperty("span").GetProperty("startLine").GetInt32(), statement.GetProperty("span").GetProperty("startColumn").GetInt32()))
            .Where(position => position.Count() == 1)
            .Select(position => position.Single())
            .ToList();
        if (statements.Count == 0)
        {
            throw new InvalidOperationException($"no statements listed for {SampleFile}");
        }

        foreach (var statement in statements)
        {
            // Only an expression, without the surrounding variables: one trace event is small, so the limit (bytes) holds the most trace events.
            await PutAsync(
                http,
                $"api/config/observation/sets/{SetId}/rows/{projectPath}/{statement.GetProperty("statementId").GetInt32()}",
                """{"trace":{"locals":false,"expressions":[{"expression":"1"}]}}""",
                stop);
        }

        await PutAsync(http, "api/config/observation/current-set", $$"""{"setId":"{{SetId}}"}""", stop);
        Console.WriteLine($"== observing {statements.Count} statements of {SampleFile} (set '{SetId}')");
        return statements[0].GetProperty("focusLink").GetString()!;
    }

    private static async Task<List<SoakSample>> SampleAsync(
        string repositoryRoot, SoakOptions options, DebuggerCommand.DebuggerSession session, HttpClient http, CdpClient tab)
    {
        var stop = session.StopRequested;
        var directory = Path.Combine(repositoryRoot, "artifacts", "soak");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"soak-{DateTime.Now:yyyyMMdd-HHmmss}-{options.Order}.tsv");
        await File.WriteAllTextAsync(path, SoakSample.Header + Environment.NewLine, stop);
        Console.WriteLine($"== sampling every {options.IntervalSeconds}s for {options.Minutes} min, order {options.Order} (samples: {path})");
        Console.WriteLine(SoakSample.Header.Replace('\t', ' '));

        var samples = new List<SoakSample>();
        var clock = Stopwatch.StartNew();
        var end = TimeSpan.FromMinutes(options.Minutes);
        for (var next = TimeSpan.Zero; next + Window <= end; next += TimeSpan.FromSeconds(options.IntervalSeconds))
        {
            if (next > clock.Elapsed)
            {
                await Task.Delay(next - clock.Elapsed, stop);
            }

            session.Debugger.Refresh();
            var cpuBefore = session.Debugger.TotalProcessorTime;
            var windowClock = Stopwatch.StartNew();
            if (!await UiActivityProbe.StartAsync(tab, stop))
            {
                throw new InvalidOperationException("the UI did not take the activity probe");
            }

            await Task.Delay(Window, stop);
            var activity = await UiActivityProbe.ReadAsync(tab, stop);
            var seconds = windowClock.Elapsed.TotalSeconds;
            session.Debugger.Refresh();
            var cpu = (session.Debugger.TotalProcessorTime - cpuBefore).TotalSeconds / seconds * 100;
            var (retainedSeconds, traceBytes) = await UsageAsync(http, stop);

            // A pane that failed to render is replaced by a notice with this button and stops updating, while the other panes keep the numbers above healthy.
            var failedPanes = int.Parse(
                await tab.EvaluateAsync("String(document.querySelectorAll('[data-pane-action=rerender]').length)", stop) ?? "0", CultureInfo.InvariantCulture);

            var sample = new SoakSample(
                clock.Elapsed.TotalSeconds,
                activity.DomBatches / seconds,
                UiActivity.Percentile(activity.TickLagsMs, 50),
                UiActivity.Percentile(activity.TickLagsMs, 95),
                cpu,
                session.Debugger.WorkingSet64 / 1024.0 / 1024.0,
                traceBytes / 1024.0 / 1024.0,
                retainedSeconds,
                failedPanes);
            samples.Add(sample);
            await File.AppendAllTextAsync(path, sample.ToLine('\t') + Environment.NewLine, stop);
            Console.WriteLine(sample.ToLine(' '));
        }

        return samples;
    }

    private static async Task<(double RetainedSeconds, double TraceBytes)> UsageAsync(HttpClient http, CancellationToken stop)
    {
        using var runs = await GetAsync(http, "api/runs", stop);
        foreach (var run in runs.RootElement.GetProperty("runs").EnumerateArray())
        {
            if (run.GetProperty("usage") is { ValueKind: JsonValueKind.Object } usage && usage.TryGetProperty("seekBack", out var seekBack) && seekBack.GetArrayLength() > 0)
            {
                return (seekBack[0].GetProperty("seconds").GetDouble(), seekBack[0].GetProperty("traceMemory").GetProperty("used").GetDouble());
            }
        }

        return (0, 0);
    }

    private static int Report(List<SoakSample> samples)
    {
        var problems = new List<string>();
        foreach (var sample in samples)
        {
            if (sample.DomUpdatesPerSecond < MinDomUpdatesPerSecond)
            {
                problems.Add($"at {sample.AtSeconds:F0}s the UI updated {sample.DomUpdatesPerSecond:F1} times a second (less than {MinDomUpdatesPerSecond})");
            }

            if (sample.FailedPanes > 0)
            {
                problems.Add($"at {sample.AtSeconds:F0}s {sample.FailedPanes} pane(s) had failed to render (see artifacts/run-debugger/debugger.log)");
            }

            if (sample.TickLagP50Ms > MaxTickLagMs)
            {
                problems.Add($"at {sample.AtSeconds:F0}s the tick shown was {sample.TickLagP50Ms:F0} ms behind (more than {MaxTickLagMs})");
            }
        }

        var quarter = samples.Count / 4;
        if (quarter >= 1)
        {
            var before = samples.Skip(samples.Count - (2 * quarter)).Take(quarter).Average(sample => sample.WorkingSetMb);
            var last = samples.Skip(samples.Count - quarter).Average(sample => sample.WorkingSetMb);
            if (last > before * MaxLateMemoryGrowth)
            {
                problems.Add($"the working set kept growing: {before:F0} MB → {last:F0} MB between the last two quarters (more than {MaxLateMemoryGrowth} times)");
            }
        }

        if (problems.Count == 0)
        {
            Console.WriteLine($"== soak passed ({samples.Count} samples)");
            return 0;
        }

        Console.Error.WriteLine($"== soak failed ({problems.Count} of the checks on {samples.Count} samples)");
        foreach (var problem in problems)
        {
            Console.Error.WriteLine($"  {problem}");
        }

        return 1;
    }

    private static async Task<JsonDocument> GetAsync(HttpClient http, string path, CancellationToken stop)
    {
        using var response = await http.GetAsync(path, stop);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop));
    }

    private static async Task PutAsync(HttpClient http, string path, string json, CancellationToken stop)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await http.PutAsync(path, content, stop);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"PUT {path} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(stop)}");
        }
    }

    /// <summary>One sample: the state of the UI and the debugger over one window.</summary>
    private sealed record SoakSample(
        double AtSeconds, double DomUpdatesPerSecond, double TickLagP50Ms, double TickLagP95Ms, double CpuPercent, double WorkingSetMb, double TraceMb, double RetainedSeconds,
        int FailedPanes)
    {
        public const string Header = "at_s\tdom_per_s\tlag_p50_ms\tlag_p95_ms\tcpu_pct\tworking_set_mb\ttrace_mb\tretained_s\tfailed_panes";

        public string ToLine(char separator) => string.Join(
            separator,
            new[] { AtSeconds, DomUpdatesPerSecond, TickLagP50Ms, TickLagP95Ms, CpuPercent, WorkingSetMb, TraceMb, RetainedSeconds }
                .Select(value => value.ToString("F1", CultureInfo.InvariantCulture))
                .Append(FailedPanes.ToString(CultureInfo.InvariantCulture)));
    }
}

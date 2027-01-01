using System.Diagnostics;
using System.Text.Json;
using RealtimeDebugger.DevCli.Supervision;
using RealtimeDebugger.Tests.Harness.Browser;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.DevCli.Debugger;

/// <summary>
/// <c>debugger</c>: closes the debugger (browser host; src/Hosts/App) → builds → starts it, and supervises it in the foreground.
/// </summary>
/// <remarks>
/// Building while it is running locks the RCL DLL so the copy fails (MSB3027), and you end up measuring an old binary without noticing the build failure.
/// The order is fixed here, and if the build fails, it is not started. If a debugger started by other means (such as F5 in VS) locks the output, the build fails.
/// </remarks>
internal static class DebuggerCommand
{
    /// <summary>The debugger that <see cref="RunAsync(string, DebuggerOptions, Func{DebuggerSession, Task{int}}?)"/> started, for the code that drives it.</summary>
    /// <param name="AccessToken">Where the Control API is, and the Access Token of this start (never written to the terminal or the logs).</param>
    /// <param name="CdpPort">The port of the browser that has the UI open.</param>
    /// <param name="StopRequested">Canceled when the user stops the command (Ctrl+C, or <c>debugger --stop</c> from another terminal).</param>
    internal sealed record DebuggerSession(AccessTokenFile AccessToken, int CdpPort, Process Debugger, CancellationToken StopRequested);

    private const int UiPort = 5710;
    private static readonly string UiUrl = $"http://localhost:{UiPort}/";
    private const int ControlApiPort = 5700;
    private static readonly string ControlUrl = $"http://127.0.0.1:{ControlApiPort}/api/runs";
    private const int CdpPort = 9222;
    private static readonly TimeSpan ControlApiLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UiLimit = TimeSpan.FromSeconds(30);

    // Name given to --debuggee → csproj (relative to the repository)
    private static readonly Dictionary<string, string> Debuggees = new()
    {
        ["console"] = "dev/samples/ConsoleSample/ConsoleSample.csproj",
        ["blazor"] = "dev/samples/BlazorServerSample/BlazorServerSample.csproj",
        ["load"] = "dev/samples/LoadSample/LoadSample.csproj",
    };

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        if (DebuggerOptions.Parse(args, Debuggees.Keys) is not { } options)
        {
            return 2;
        }

        return await RunAsync(repositoryRoot, options, whileRunning: null);
    }

    /// <summary>
    /// Builds and starts the debugger as <c>debugger</c> does, and then runs <paramref name="whileRunning"/> instead of waiting to be stopped.
    /// Everything started is closed when it returns (for the commands that drive a debugger for a while, such as <c>soak</c>).
    /// </summary>
    public static async Task<int> RunAsync(string repositoryRoot, DebuggerOptions options, Func<DebuggerSession, Task<int>>? whileRunning)
    {
        var stateDirectory = Path.Combine(repositoryRoot, "artifacts", "run-debugger");
        Console.WriteLine("== stop previous");
        Supervisor.CloseRecorded(stateDirectory);
        if (options.Stop)
        {
            return 0;
        }

        // Grace period until the file handles are released. Building immediately can hit MSB3027.
        await Task.Delay(TimeSpan.FromSeconds(1));

        var project = Path.Combine(repositoryRoot, "src", "Hosts", "App", "RealtimeDebugger.Hosts.App.csproj");
        var debuggeeProject = options.Debuggee is { } name ? Path.Combine(repositoryRoot, Debuggees[name]) : null;

        Console.WriteLine("== build");
        // Build the debuggee first as well (if it fails, the debugger is not started either)
        foreach (var target in (string?[])[project, debuggeeProject])
        {
            if (target != null && await Dotnet.RunAsync("build", target) != 0)
            {
                Console.Error.WriteLine($"build failed: {target}");
                return 1;
            }
        }

        var debuggerStart = await DebuggerStartInfoAsync(project);
        if (!options.Launch)
        {
            Console.WriteLine($"== built: {debuggerStart.FileName}");
            return 0;
        }

        string? browser = null;
        if (options.Cdp && (browser = BrowserLaunch.FindExecutable()) is null)
        {
            Console.Error.WriteLine($"no browser found (set {BrowserLaunch.BrowserPathEnvironmentVariableName} or install Chrome)");
            return 1;
        }

        await using var supervisor = new Supervisor(stateDirectory);
        try
        {
            return await LaunchAsync(supervisor, stateDirectory, options, debuggerStart, debuggeeProject, browser, whileRunning);
        }
        catch (OperationCanceledException) when (supervisor.StopRequested.IsCancellationRequested)
        {
            Console.WriteLine("== stopped");
            return 0;
        }
    }

    private static async Task<int> LaunchAsync(
        Supervisor supervisor, string stateDirectory, DebuggerOptions options, ProcessStartInfo debuggerStart, string? debuggeeProject, string? browser,
        Func<DebuggerSession, Task<int>>? whileRunning)
    {
        // When opening the CDP browser ourselves, do not let the debugger open the default browser.
        if (options.Cdp)
        {
            debuggerStart.ArgumentList.Add("--no-browser");
        }

        Console.WriteLine($"== launch: {debuggerStart.FileName} {string.Join(' ', debuggerStart.ArgumentList)}");
        var debugger = supervisor.Start("debugger", debuggerStart, Path.Combine(stateDirectory, "debugger.log"));

        // Wait until the debugger writes the Access Token file and the Control API answers with that value. Start the debuggee after that
        // (if started first, the debuggee's connection goes into a retry wait). The UI and the browser are also opened with the value in the file.
        if (await HttpWait.UntilControlApiAsync(ControlApiPort, ControlApiLimit, debugger.Process, supervisor.StopRequested) is not { } accessToken)
        {
            Console.Error.WriteLine(
                $"debugger did not answer: {ControlUrl} with the access token in {AccessTokenFile.PathOf(ControlApiPort)} (log: {debugger.LogPath})");
            return 1;
        }

        // The URL with the value is only passed to the wait and the browser; it is never written to the terminal or the logs.
        var uiUrlWithToken = accessToken.UiUrlWithToken ?? UiUrl;
        string? appUrl = null;
        if (debuggeeProject != null)
        {
            // Start with dotnet run so that launchSettings (applicationUrl and environment variables of a Web debuggee) take effect the same as with F5 in VS.
            var debuggeeLog = Path.Combine(stateDirectory, "debuggee.log");
            Console.WriteLine($"== debuggee: {options.Debuggee} (log: {debuggeeLog})");
            supervisor.Start("debuggee", Dotnet.StartInfo("run", "--no-build", "--project", debuggeeProject), debuggeeLog);
            appUrl = ApplicationUrl(debuggeeProject);
        }

        // Announce and open the tab only after the UI endpoint is open (opening first leaves a page that cannot connect).
        // Request it with ?token= (the endpoint moves the value into a cookie and redirects to the URL without it, so it has answered if the page redirected to returns 200)
        if (!await HttpWait.UntilOkAsync(uiUrlWithToken, UiLimit, debugger.Process, supervisor.StopRequested))
        {
            Console.Error.WriteLine($"debugger UI did not answer: {UiUrl} (log: {debugger.LogPath})");
            return 1;
        }

        if (browser != null)
        {
            var profile = await BrowserProfile.CreateDisposableAsync(browser, CancellationToken.None);
            var browserStart = new ProcessStartInfo(browser);
            foreach (var argument in BrowserLaunch.Arguments(CdpPort, profile, options.Headless, uiUrlWithToken))
            {
                browserStart.ArgumentList.Add(argument);
            }

            Console.WriteLine($"== browser: {browser} (CDP {CdpPort}, profile {profile})");
            supervisor.Start("browser", browserStart, Path.Combine(stateDirectory, "browser.log"));
        }

        // Agents wait for this line before touching the UI (dev/tools/DevCli/README.md「debugger」)
        Console.WriteLine(
            $"ready: ui={UiUrl}" + (browser != null ? $" cdp={CdpPort}" : "") + (appUrl != null ? $" app={appUrl}" : ""));
        Console.WriteLine($"== running (Ctrl+C or 'dotnet dev.cs debugger --stop' stops everything; logs: {stateDirectory})");
        return whileRunning is null
            ? await supervisor.RunUntilStoppedAsync(debugger)
            : await whileRunning(new DebuggerSession(accessToken, CdpPort, debugger.Process, supervisor.StopRequested));
    }

    /// <summary>How to start the built debugger (the apphost if there is one, otherwise dotnet &lt;dll&gt;).</summary>
    private static async Task<ProcessStartInfo> DebuggerStartInfoAsync(string project)
    {
        // Old output remains when the TFM is upgraded, so use what the csproj outputs now, not "the newest exe".
        var dll = await Dotnet.GetPropertyAsync(project, "TargetPath");
        return Dotnet.AppStartInfo(Path.ChangeExtension(dll, null))
            ?? throw new InvalidOperationException($"not built: {dll}");
    }

    /// <summary>URL of a Web debuggee (the first applicationUrl in launchSettings). Only displayed; the browser is not opened.</summary>
    private static string? ApplicationUrl(string debuggeeProject)
    {
        var launchSettings = Path.Combine(Path.GetDirectoryName(debuggeeProject)!, "Properties", "launchSettings.json");
        if (!File.Exists(launchSettings))
        {
            return null;
        }

        using var document = JsonDocument.Parse(
            File.ReadAllText(launchSettings),
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (!document.RootElement.TryGetProperty("profiles", out var profiles))
        {
            return null;
        }

        return profiles.EnumerateObject()
            .Select(profile => profile.Value.TryGetProperty("applicationUrl", out var url) ? url.GetString() : null)
            .FirstOrDefault(url => url != null);
    }
}

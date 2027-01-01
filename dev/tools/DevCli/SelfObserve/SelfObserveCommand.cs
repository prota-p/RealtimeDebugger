using System.Diagnostics;
using RealtimeDebugger.DevCli.Supervision;
using RealtimeDebugger.Tests.Harness.Browser;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.DevCli.SelfObserve;

/// <summary>
/// <c>self-observe</c>: builds the set for self-observation (viewing RTD with RTD; self-observation.md「Layout」), starts the 3 tiers (supervisor in the foreground), and stops them.
/// </summary>
/// <remarks>
/// The observing side (the runtime, the transformer, the observer debugger) is all taken from one "stable set" built from a certain commit.
/// Within the set, only the runtime is built with .Stable added to the assembly names, so that it lives in the process of the RTD under development together with the assemblies of the same name under development.
/// Everything is stored in artifacts/self-observe/ (stable/ = the set, latest/ = the instrumented RTD under development, observer/ and latest-root/ = the .rtd of each,
/// logs/ = the output of what was started, processes.tsv = the record of what was started). The user decides when to rebuild the set.
/// </remarks>
internal static class SelfObserveCommand
{
    private const string Configuration = "Debug";
    private const int ObserverPort = 5310;
    private const int ObserverUiPort = 5311;
    private const int LatestPort = 5300;
    private const int LatestUiPort = 5301;
    private const int CdpPort = 9223;
    private const string BrowserRole = "browser";
    private const string DebuggeeRole = "debuggee";
    private static readonly TimeSpan DebuggerLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DownLimit = TimeSpan.FromSeconds(20);

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        if (SelfObserveOptions.Parse(args) is not { } options)
        {
            return 2;
        }

        var paths = new SelfObservePaths(repositoryRoot);
        return options.Command switch
        {
            "build" => await BuildAsync(paths, options),
            "up" => await UpAsync(paths, options),
            _ => await DownAsync(paths),
        };
    }

    private static async Task<int> BuildAsync(SelfObservePaths paths, SelfObserveOptions options)
    {
        if (Supervisor.IsRunning(paths.Root))
        {
            Console.Error.WriteLine("self-observation is up (its debuggers lock the output); run 'dotnet dev.cs self-observe down' first");
            return 1;
        }

        // The observer debugger of the set is published from the usual obj / bin, so if a debugger is running from the usual output, this fails with MSB3027.
        if (Supervisor.IsRunning(Path.Combine(paths.RepositoryRoot, "artifacts", "run-debugger")))
        {
            Console.Error.WriteLine("the debugger started by 'dotnet dev.cs debugger' is running; stop it first ('dotnet dev.cs debugger --stop')");
            return 1;
        }

        if ((options.RefreshStable || !File.Exists(paths.StableCommit)) && !await BuildStableAsync(paths))
        {
            return 1;
        }

        Console.WriteLine($"== stable from: {File.ReadAllText(paths.StableCommit).Trim()}");
        return await BuildLatestAsync(paths) ? 0 : 1;
    }

    private static async Task<bool> BuildStableAsync(SelfObservePaths paths)
    {
        Console.WriteLine($"== stable: {paths.Stable}");
        Folders.Delete(paths.Stable);
        Folders.Delete(Path.Combine(paths.Root, "stable-build"));

        // The observer debugger and the transformer are separate processes, so they are not renamed (even with the same name, they are separated by port and process.
        // Renaming would change the paths of the UI's static assets and break the observer UI). All that is needed is that they are the same version as the runtime and
        // that they are in a separate folder that the usual build does not overwrite
        if (!await Dotnet.RunOrReportAsync("publish", paths.Source("src/Hosts/App/RealtimeDebugger.Hosts.App.csproj"), "-c", Configuration, "-o", Path.Combine(paths.Stable, "debugger"))
            || !await Dotnet.RunOrReportAsync("publish", paths.Source("src/Transformation/RealtimeDebugger.Transformation.csproj"), "-c", Configuration, "-o", Path.Combine(paths.Stable, "transformer"))
            // Only the runtime that lives in the process of the RTD under development (Instrumentation, and the Protocol it uses) is renamed
            || !await Dotnet.RunOrReportAsync("publish", paths.Source("src/Instrumentation/RealtimeDebugger.Instrumentation.csproj"), "-c", Configuration, "-p:RtdAssemblySuffix=.Stable", "-o", Path.Combine(paths.Stable, "runtime")))
        {
            return false;
        }

        // The targets build the arguments of the transformer, so put the same version as the transformer in the set
        Directory.CreateDirectory(Path.Combine(paths.Stable, "build"));
        File.Copy(
            paths.Source("src/Instrumentation/build/RealtimeDebugger.Instrumentation.targets"),
            Path.Combine(paths.Stable, "build", "RealtimeDebugger.Instrumentation.targets"));

        // Write this last (so that a set that failed partway is not mistaken for one that "exists")
        var commit = Git.Output(paths.RepositoryRoot, "rev-parse", "HEAD");
        var dirty = Git.Output(paths.RepositoryRoot, "status", "--porcelain").Length > 0 ? " (dirty)" : "";
        File.WriteAllText(paths.StableCommit, commit + dirty + "\n");
        return true;
    }

    private static async Task<bool> BuildLatestAsync(SelfObservePaths paths)
    {
        Console.WriteLine($"== latest: {Path.Combine(paths.Root, "latest")}");
        // Screen capture is not referenced by the host but bundled with an MSBuild task (the csproj of src/Hosts/App), so it is not part of the host's restore.
        // In a build with the output location (obj) moved, there is no restore result there, so create it first
        if (!await Dotnet.RunOrReportAsync("restore", paths.Source("src/WindowsScreenCapture/RealtimeDebugger.WindowsScreenCapture.csproj"), "-p:RtdSelfObserve=true")
            || !await Dotnet.RunOrReportAsync("build", paths.Source("src/Hosts/App/RealtimeDebugger.Hosts.App.csproj"), "-c", Configuration, "-p:RtdSelfObserve=true"))
        {
            return false;
        }

        if (Dotnet.AppStartInfo(paths.LatestApp) is null)
        {
            Console.Error.WriteLine($"not built: {paths.LatestApp}");
            return false;
        }

        Console.WriteLine($"== built: {paths.LatestApp}");
        return true;
    }

    private static async Task<int> UpAsync(SelfObservePaths paths, SelfObserveOptions options)
    {
        if (Dotnet.AppStartInfo(paths.ObserverApp) is not { } observerStart || Dotnet.AppStartInfo(paths.LatestApp) is not { } latestStart)
        {
            Console.Error.WriteLine("not built. run: dotnet dev.cs self-observe build");
            return 1;
        }

        if (Supervisor.IsRunning(paths.Root))
        {
            Console.Error.WriteLine("already up. run: dotnet dev.cs self-observe down");
            return 1;
        }

        Supervisor.CloseRecorded(paths.Root);
        string? browser = null;
        if (options.Headless && (browser = BrowserLaunch.FindExecutable()) is null)
        {
            Console.Error.WriteLine($"no browser found (set {BrowserLaunch.BrowserPathEnvironmentVariableName} or install Chrome)");
            return 1;
        }

        PrintStableAge(paths);
        var observerRoot = Path.Combine(paths.Root, "observer");
        var latestRoot = Path.Combine(paths.Root, "latest-root");
        Directory.CreateDirectory(Path.Combine(observerRoot, ".rtd"));
        Directory.CreateDirectory(Path.Combine(latestRoot, ".rtd"));

        await using var supervisor = new Supervisor(paths.Root);
        try
        {
            // The observer UI is for humans to look at. The debugger itself opens the default browser with the URL that has the Access Token (--no-browser is not added).
            string[] observerUi = options.ObserverUi ? ["--ui-port", $"{ObserverUiPort}"] : ["--no-ui"];
            AddArguments(observerStart, ["--port", $"{ObserverPort}", .. observerUi, "--root", observerRoot]);
            if (await StartDebuggerAsync(supervisor, paths, "observer", observerStart, ObserverPort) is not { Debugger: var observer })
            {
                return 1;
            }

            // The RTD under development also starts from inside the repository, so without --root it would use the repository's .rtd (the session of the usual debugger)
            AddArguments(latestStart, ["--port", $"{LatestPort}", "--ui-port", $"{LatestUiPort}", "--no-browser", "--root", latestRoot]);
            latestStart.Environment["RTD_OBSERVATION_URL"] = $"ws://localhost:{ObserverPort}/ws";
            if (await StartDebuggerAsync(supervisor, paths, "latest", latestStart, LatestPort) is not { Debugger: var latest, AccessToken: var latestToken })
            {
                return 1;
            }

            if (!options.NoDebuggee && !await StartDebuggeeAsync(supervisor, paths))
            {
                return 1;
            }

            if (browser != null)
            {
                var profile = await BrowserProfile.CreateDisposableAsync(browser, CancellationToken.None);
                var browserStart = new ProcessStartInfo(browser);
                // The URL with the value is only passed to the browser; it is never written to the terminal or the logs.
                AddArguments(browserStart, BrowserLaunch.Arguments(CdpPort, profile, headless: true, latestToken.UiUrlWithToken ?? $"http://localhost:{LatestUiPort}/"));
                Console.WriteLine($"== browser: {browser} (CDP {CdpPort})");
                supervisor.Start(BrowserRole, browserStart, paths.Log(BrowserRole));
            }

            // Agents and the real-environment tests wait for this line before applying observation
            Console.WriteLine(
                $"ready: observer=http://127.0.0.1:{ObserverPort}/api/runs"
                + (options.ObserverUi ? $" observer-ui=http://localhost:{ObserverUiPort}/" : "")
                + $" latest=http://127.0.0.1:{LatestPort}/api/runs latest-ui=http://localhost:{LatestUiPort}/"
                + (browser != null ? $" cdp={CdpPort}" : ""));
            Console.WriteLine($"== running (Ctrl+C or 'dotnet dev.cs self-observe down' stops everything; logs: {Path.Combine(paths.Root, "logs")})");
            return await supervisor.RunUntilStoppedAsync(observer, latest);
        }
        catch (OperationCanceledException) when (supervisor.StopRequested.IsCancellationRequested)
        {
            Console.WriteLine("== stopped");
            return 0;
        }
    }

    /// <summary>
    /// Starts a debugger and waits until the Access Token file is written and the Control API answers with that value. If it does not answer, shows where the output is and returns null.
    /// </summary>
    private static async Task<(LoggedProcess Debugger, AccessTokenFile AccessToken)?> StartDebuggerAsync(
        Supervisor supervisor, SelfObservePaths paths, string name, ProcessStartInfo startInfo, int port)
    {
        Console.WriteLine($"== {name}: {startInfo.FileName} {string.Join(' ', startInfo.ArgumentList)} (log: {paths.Log(name)})");
        var debugger = supervisor.Start(name, startInfo, paths.Log(name));
        if (await HttpWait.UntilControlApiAsync(port, DebuggerLimit, debugger.Process, supervisor.StopRequested) is { } accessToken)
        {
            return (debugger, accessToken);
        }

        Console.Error.WriteLine($"{name} did not answer on port {port} with the access token in {AccessTokenFile.PathOf(port)} (see {debugger.LogPath})");
        if (!File.Exists(AccessTokenFile.PathOf(port)))
        {
            // If the set was built from a commit without the token, the observer debugger does not write the file.
            Console.Error.WriteLine("  no access token file was written. If the stable set predates the access token, run: dotnet dev.cs self-observe build --refresh-stable");
        }

        return null;
    }

    private static async Task<bool> StartDebuggeeAsync(Supervisor supervisor, SelfObservePaths paths)
    {
        var build = supervisor.Start(
            "debuggee-build",
            Dotnet.StartInfo("build", paths.Source("dev/samples/ConsoleSample/ConsoleSample.csproj"), "-c", Configuration),
            paths.Log("debuggee-build"));
        if (await build.WaitForExitAsync(supervisor.StopRequested) != 0)
        {
            Console.Error.WriteLine($"debuggee build failed (see {build.LogPath})");
            return false;
        }

        var app = paths.Source($"dev/samples/ConsoleSample/bin/{Configuration}/net10.0/ConsoleSample");
        var startInfo = Dotnet.AppStartInfo(app) ?? throw new InvalidOperationException($"not built: {app}");
        startInfo.Environment["RTD_OBSERVATION_URL"] = $"ws://localhost:{LatestPort}/ws";
        Console.WriteLine($"== debuggee: {startInfo.FileName} (log: {paths.Log("debuggee")})");
        supervisor.Start(DebuggeeRole, startInfo, paths.Log(DebuggeeRole));
        return true;
    }

    private static async Task<int> DownAsync(SelfObservePaths paths)
    {
        // Stop the debuggers with a shutdown request (they finish writing the configuration and the session). When both have exited, the supervisor closes the rest and exits.
        // Attach the value in the Access Token file to the request. If there is no file, send it without a value (an observer from a set that predates the token accepts it;
        // a current debugger rejects it, but if it remains, it is closed from the records below).
        foreach (var port in (int[])[LatestPort, ObserverPort])
        {
            using var http = AccessTokenFile.TryRead(port) is { } accessToken
                ? accessToken.CreateHttpClient(TimeSpan.FromSeconds(2))
                : new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(2) };
            try
            {
                using var body = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
                using var response = await http.PostAsync("/api/shutdown", body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Not started, or already stopped.
            }
        }

        // Close the browser and the debuggee immediately. The instrumented RTD under development does not stop on a shutdown request while a UI circuit (browser) is still connected (B187).
        Supervisor.CloseRecordedRoles(paths.Root, BrowserRole, DebuggeeRole);

        var startedAt = Stopwatch.GetTimestamp();
        while (Supervisor.IsRunning(paths.Root) && Stopwatch.GetElapsedTime(startedAt) < DownLimit)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        // Close debuggers that did not answer, and anything left behind, from the records
        Supervisor.CloseRecorded(paths.Root);
        Console.WriteLine("== down");
        return 0;
    }

    /// <summary>Outputs the difference between the commit the set was built from and HEAD (to notice when observing with an outdated set).</summary>
    private static void PrintStableAge(SelfObservePaths paths)
    {
        var stableFrom = File.Exists(paths.StableCommit) ? File.ReadAllText(paths.StableCommit).Trim() : "unknown";
        var stableCommit = stableFrom.Split(' ')[0];
        try
        {
            var head = Git.Output(paths.RepositoryRoot, "rev-parse", "HEAD");
            var age = stableCommit == head
                ? "same commit as HEAD"
                : $"{Git.Output(paths.RepositoryRoot, "rev-list", "--count", $"{stableCommit}..HEAD")} commits behind HEAD {head[..7]}";
            Console.WriteLine($"== stable: {stableFrom} ({age}; refresh: dotnet dev.cs self-observe build --refresh-stable)");
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine($"== stable: {stableFrom}");
        }
    }

    private static void AddArguments(ProcessStartInfo startInfo, IEnumerable<string> arguments)
    {
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }
}

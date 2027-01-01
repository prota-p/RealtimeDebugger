using System.Diagnostics;
using System.Security;
using System.Text.Json;

namespace RealtimeDebugger.DevCli.Rehearse;

/// <summary>
/// <c>rehearse &lt;folder of packages&gt;</c>: in a fresh Windows Sandbox, installs the packages the way the README says and checks that a new app is observed.
/// </summary>
/// <remarks>
/// The Sandbox is held by the id that <c>wsb start</c> returns, and only that id is stopped: a person may have another Sandbox open.
/// The steps run as the logged-on user of the Sandbox (<c>wsb connect</c> logs on), because that is how a user installs;
/// without a logon nothing runs, and as System the tool and the token file would go to the system profile.
/// </remarks>
internal static class RehearseCommand
{
    private const string Usage = "usage: dotnet dev.cs rehearse <folder with the .nupkg files> [--player <folder of an instrumented Unity Player>] [--keep]";

    private const string ScriptName = "rehearse.ps1";

    private static readonly string[] PackageIds = ["RealtimeDebugger", "RealtimeDebugger.Instrumentation"];

    private static readonly TimeSpan LogonLimit = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan ScriptLimit = TimeSpan.FromMinutes(15);

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        var keep = args.Contains("--keep");
        string feed;
        string? player;
        switch (args.Where(arg => arg != "--keep").ToArray())
        {
            case [var folder] when !folder.StartsWith('-'):
                (feed, player) = (folder, null);
                break;
            case [var folder, "--player", var playerFolder] when !folder.StartsWith('-'):
                (feed, player) = (folder, Path.GetFullPath(playerFolder));
                break;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }

        if (player is not null && !Directory.EnumerateFiles(player, "*.exe").Any(file => !Path.GetFileName(file).StartsWith("UnityCrashHandler", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine($"{player} holds no Player executable");
            return 2;
        }

        if (!OperatingSystem.IsWindows() || await WsbAsync(TimeSpan.FromSeconds(30), "list", "--raw") is not { ExitCode: 0 })
        {
            Console.Error.WriteLine(
                "rehearse needs Windows Sandbox and its command line 'wsb' (Windows 11 24H2 or later). Turn the feature on as an administrator and restart: " +
                "Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All " +
                "(inside a virtual machine, the host must expose virtualization to it first).");
            return 2;
        }

        var packages = PackageIds.Select(id => FindPackage(feed, id)).ToArray();
        if (packages.Any(package => package is null))
        {
            Console.Error.WriteLine($"{feed} must hold one .nupkg of each of: {string.Join(", ", PackageIds)}");
            return 2;
        }

        var work = Path.Combine(repositoryRoot, "artifacts", "rehearse");
        var input = Path.Combine(work, "in");
        var output = Path.Combine(work, "out");
        Folders.Delete(work);
        Directory.CreateDirectory(Path.Combine(input, "feed"));
        Directory.CreateDirectory(output);
        foreach (var package in packages)
        {
            File.Copy(package!, Path.Combine(input, "feed", Path.GetFileName(package!)));
        }

        await using (var script = typeof(RehearseCommand).Assembly.GetManifestResourceStream(ScriptName)!)
        await using (var file = File.Create(Path.Combine(input, ScriptName)))
        {
            await script.CopyToAsync(file);
        }

        Console.WriteLine($"=== rehearse: {string.Join(", ", packages.Select(Path.GetFileName))} ===");
        var started = await WsbAsync(TimeSpan.FromMinutes(2), "start", "--raw", "--config", Configuration(input, output, player));
        if (started is not { ExitCode: 0 } || ReadString(started.Output, "Id") is not { } id)
        {
            Console.Error.WriteLine($"wsb start failed: {started?.Output}");
            return 1;
        }

        Console.WriteLine($"sandbox {id} started; logs: {output}");
        // Ctrl+C must not leave the Sandbox behind
        var stopped = 0;
        void Stop()
        {
            if (!keep && Interlocked.Exchange(ref stopped, 1) == 0)
            {
                WsbAsync(TimeSpan.FromMinutes(1), "stop", "--id", id).GetAwaiter().GetResult();
            }
        }

        Console.CancelKeyPress += (_, _) => Stop();
        try
        {
            var passed = await RunStepsAsync(id, output, keep, withPlayer: player is not null);
            if (keep)
            {
                Console.WriteLine($"the sandbox is left open with the debugger and the app running. Close it with: wsb stop --id {id}");
            }

            return passed ? 0 : 1;
        }
        finally
        {
            Stop();
        }
    }

    private static async Task<bool> RunStepsAsync(string id, string output, bool keep, bool withPlayer)
    {
        if (await WsbAsync(TimeSpan.FromMinutes(1), "connect", "--id", id) is not { ExitCode: 0 })
        {
            Console.Error.WriteLine("wsb connect failed (the steps run as the logged-on user, and connecting is what logs on)");
            return false;
        }

        var logonDeadline = Stopwatch.StartNew();
        while (await ExecuteAsync(id, TimeSpan.FromSeconds(30), "cmd.exe /c exit 0") is not { ExitCode: 0 })
        {
            if (logonDeadline.Elapsed > LogonLimit)
            {
                Console.Error.WriteLine("no logon session appeared in the sandbox");
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        var script = $@"powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\rehearse\in\{ScriptName}" + (keep ? " -Keep" : "") + (withPlayer ? " -Player" : "");
        var executed = await ExecuteAsync(id, ScriptLimit, script);
        var resultFile = Path.Combine(output, "result.json");
        if (!File.Exists(resultFile))
        {
            Console.Error.WriteLine(executed is null
                ? $"the steps did not finish in {ScriptLimit.TotalMinutes:0} minutes (see progress.log)"
                : $"the steps wrote no result: {executed.Output}");
            return false;
        }

        using var result = JsonDocument.Parse(await File.ReadAllTextAsync(resultFile));
        var failed = 0;
        foreach (var step in result.RootElement.EnumerateArray())
        {
            var ok = step.GetProperty("ok").GetBoolean();
            failed += ok ? 0 : 1;
            var detail = step.GetProperty("detail").GetString();
            Console.WriteLine($"  {(ok ? "ok" : "NG")}  {step.GetProperty("name").GetString()}{(string.IsNullOrEmpty(detail) ? "" : $" ({detail})")}");
        }

        Console.WriteLine(failed == 0 && executed is { ExitCode: 0 }
            ? $"=== rehearse: all {result.RootElement.GetArrayLength()} steps passed ==="
            : $"=== rehearse: {failed} step(s) failed ===");
        return failed == 0 && executed is { ExitCode: 0 };
    }

    /// <summary>The newest .nupkg of exactly this package id (a version starts with a digit, so <c>RealtimeDebugger.Instrumentation.*</c> is not taken for <c>RealtimeDebugger</c>).</summary>
    private static string? FindPackage(string feed, string id) =>
        Directory.Exists(feed)
            ? Directory.EnumerateFiles(feed, id + ".*.nupkg")
                .Where(file => char.IsAsciiDigit(Path.GetFileName(file)[id.Length + 1]))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;

    /// <summary>The packages and the script are handed over read-only; only the folder for logs can be written from inside.</summary>
    private static string Configuration(string input, string output, string? player) =>
        "<Configuration><MappedFolders>" +
        MappedFolder(input, @"C:\rehearse\in", readOnly: true) +
        MappedFolder(output, @"C:\rehearse\out", readOnly: false) +
        (player is null ? "" : MappedFolder(player, @"C:\rehearse\player", readOnly: true)) +
        "</MappedFolders><Networking>Enable</Networking></Configuration>";

    private static string MappedFolder(string host, string sandbox, bool readOnly) =>
        $"<MappedFolder><HostFolder>{SecurityElement.Escape(host)}</HostFolder><SandboxFolder>{sandbox}</SandboxFolder>" +
        $"<ReadOnly>{(readOnly ? "true" : "false")}</ReadOnly></MappedFolder>";

    /// <summary>Runs a command as the logged-on user of the Sandbox and waits for it. The exit code is the command's.</summary>
    private static async Task<WsbResult?> ExecuteAsync(string id, TimeSpan limit, string command)
    {
        var result = await WsbAsync(limit, "exec", "--raw", "--id", id, "--run-as", "ExistingLogin", "--command", command);
        return result is { ExitCode: 0 } && ReadInt32(result.Output, "ExitCode") is { } exitCode ? result with { ExitCode = exitCode } : result;
    }

    /// <summary>null when wsb is missing or did not end within the limit.</summary>
    private static async Task<WsbResult?> WsbAsync(TimeSpan limit, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("wsb") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(limit);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            // 'wsb connect' leaves the window's process holding the pipes, so the streams never end: take what arrived
            var streams = Task.WhenAll(output, errors);
            await Task.WhenAny(streams, Task.Delay(TimeSpan.FromSeconds(2)));
            return new WsbResult(process.ExitCode, streams.IsCompletedSuccessfully ? (output.Result + errors.Result).Trim() : "");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ReadString(string json, string property) =>
        TryParse(json) is { } document && document.RootElement.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static int? ReadInt32(string json, string property) =>
        TryParse(json) is { } document && document.RootElement.TryGetProperty(property, out var value) ? value.GetInt32() : null;

    private static JsonDocument? TryParse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record WsbResult(int ExitCode, string Output);
}

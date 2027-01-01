using System.Diagnostics;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness.Debugger;

/// <summary>Starts and stops the 3 tiers of self-observation (watching RTD with RTD) by calling the development entry point (<c>dotnet dev.cs self-observe</c>) as is.</summary>
/// <remarks>
/// There is one authority for the procedure (self-observation.md「Layout」). This only calls the entry point, leaves the output in a log, and tells the storage location.
/// <c>up</c> is a supervisor that keeps running in the foreground, so this waits for the <c>ready:</c> line and returns; <c>down</c> stops it.
/// </remarks>
internal sealed class SelfObservationCli
{
    private SelfObservationCli(string repositoryRoot)
    {
        RepositoryRoot = repositoryRoot;
    }

    public string RepositoryRoot { get; }

    public string Root => Path.Combine(RepositoryRoot, "artifacts", "self-observe");

    /// <summary>The DLL of the given project in the instrumented RTD under development (has the Instrumentation Map embedded).</summary>
    public string InstrumentedAssemblyPath(string projectName) =>
        Path.Combine(Root, "latest", "bin", projectName, "Debug", "net10.0", projectName + ".dll");

    public static SelfObservationCli Locate()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RealtimeDebugger.slnx")))
            {
                return new SelfObservationCli(directory.FullName);
            }
        }

        throw new InvalidOperationException("Solution root not found.");
    }

    /// <summary>Runs a subcommand (build / down) and waits for it to finish. On failure, throws with the location of the log.</summary>
    public async Task RunAsync(string command, CancellationToken ct, params string[] options)
    {
        await using var process = Start(command, options);
        var exitCode = await process.WaitForExitAsync(ct);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"self-observe {command} failed with exit code {exitCode} (see {process.LogPath})");
        }
    }

    /// <summary>Starts <c>up</c> and waits until the <c>ready:</c> line appears. Disposing closes the whole tree of the supervisor (normally, call <c>down</c> first).</summary>
    public async Task<LoggedProcess> UpAsync(CancellationToken ct, params string[] options)
    {
        var process = Start("up", options);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TestTimeouts.SelfObservationUp);
            await process.WaitForLineAsync(line => line.StartsWith("ready:", StringComparison.Ordinal), limit.Token);
            return process;
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }
    }

    private LoggedProcess Start(string command, string[] options)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path) { WorkingDirectory = RepositoryRoot };
        foreach (var argument in (string[])[Path.Combine(RepositoryRoot, "dev.cs"), "self-observe", command, .. options])
        {
            startInfo.ArgumentList.Add(argument);
        }

        return LoggedProcess.Start($"self-observe {command}", startInfo, Path.Combine(Root, "logs", $"cli-{command}.log"));
    }
}

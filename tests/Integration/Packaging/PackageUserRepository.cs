using System.Diagnostics;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// A throwaway repository outside this one that uses our packages as their users do: the instrumentation package is packed and restored from a local feed,
/// and the debugger tool is packed and installed from it.
/// </summary>
/// <remarks>
/// Each package is made once per run from the output of the build before the test (it is not rebuilt). The NuGet folder is kept separate under artifacts, and nothing is written to the user's cache.
/// </remarks>
internal sealed class PackageUserRepository : IDisposable
{
    public const string PackageVersion = "0.0.0-smoke";
    public const string PackageReference = $"""<PackageReference Include="RealtimeDebugger.Instrumentation" Version="{PackageVersion}" />""";

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private const string ToolId = "RealtimeDebugger";

    // The same version is packed again, so the feed of the last run is deleted once, before the first package of this run
    private static readonly Lazy<Task> CleanFeed = new(() =>
    {
        Delete(Feed);
        return Task.CompletedTask;
    });

    private static readonly Lazy<Task> InstrumentationPack = new(PackInstrumentationAsync);

    private static readonly Lazy<Task> ToolPack = new(() => PackAsync(Path.Combine("src", "Hosts", "App", "RealtimeDebugger.Hosts.App.csproj"), ToolId));

    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("rtd-package-");
    private readonly string _logPrefix;
    private int _commands;

    /// <param name="logPrefix">Start of the names of the log files (artifacts/package-smoke/), so that the tests do not overwrite each other's logs.</param>
    public PackageUserRepository(string logPrefix)
    {
        _logPrefix = logPrefix;
        Directory.CreateDirectory(Path.Combine(Root, ".rtd"));

        // The same form that pack shows to users (RealtimeDebugger* comes only from the local feed). The sources of other configuration files are not inherited
        Write("nuget.config", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{Packages}" />
              </config>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                <add key="rtd-local" value="{Feed}" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
                <packageSource key="rtd-local"><package pattern="RealtimeDebugger*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
    }

    /// <summary>The temporary folder that holds the repository. Files a test places next to it are deleted together.</summary>
    public string Work => _work.FullName;

    public string Root => Path.Combine(Work, "repo");

    private static string Artifacts => Path.Combine(RepositoryRoot(), "artifacts", "package-smoke");

    private static string Feed => Path.Combine(Artifacts, "feed");

    private static string Packages => Path.Combine(Artifacts, "nuget-packages");

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>A file of the instrumentation package as NuGet extracted it for this repository.</summary>
    public static string InstrumentationPackageFile(params string[] parts) =>
        Path.Combine([Packages, "realtimedebugger.instrumentation", PackageVersion, .. parts]);

    public void Write(string relativePath, string content)
    {
        var path = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Puts the marker there as the debugger does at its start, and returns its path.</summary>
    public string WriteMarker() => RtdDirectory.Prepare(PathOf(".rtd")).WrittenMarkerPath!;

    /// <summary>Runs dotnet in the repository, and fails unless it succeeds. Returns the output.</summary>
    public async Task<string> DotnetAsync(params string[] arguments)
    {
        var (exitCode, output, log) = await TryDotnetAsync(arguments);
        Assert.True(exitCode == 0, $"dotnet {string.Join(' ', arguments)} failed with exit code {exitCode} (log: {log})");
        return output;
    }

    /// <summary>Runs dotnet in the repository, and fails unless it fails. Returns the output.</summary>
    public async Task<string> FailingDotnetAsync(params string[] arguments)
    {
        var (exitCode, output, log) = await TryDotnetAsync(arguments);
        Assert.True(exitCode != 0, $"dotnet {string.Join(' ', arguments)} succeeded although it should fail (log: {log})");
        return output;
    }

    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Antivirus sometimes has a newly created DLL open. It is a temporary folder, so it may be left
        }
    }

    /// <summary>
    /// Installs the debugger tool from the local feed into <c>tool/</c> next to the repository, as users install it (<c>dotnet tool install --tool-path</c>),
    /// and returns the path of the command <c>rtd</c>.
    /// </summary>
    public async Task<string> InstallToolAsync()
    {
        var toolPath = Path.Combine(Work, "tool");
        var (exitCode, _, log) = await TryDotnetAsync(ToolPack,
            ["tool", "install", ToolId, "--tool-path", toolPath, "--version", PackageVersion, "--configfile", PathOf("nuget.config")]);
        Assert.True(exitCode == 0, $"dotnet tool install failed with exit code {exitCode} (log: {log})");
        return Path.Combine(toolPath, OperatingSystem.IsWindows() ? "rtd.exe" : "rtd");
    }

    /// <summary>A log file next to the logs of the dotnet commands of this repository.</summary>
    public string LogPath(string name) => Path.Combine(Artifacts, $"{_logPrefix}-{name}.log");

    private Task<(int ExitCode, string Output, string Log)> TryDotnetAsync(string[] arguments) => TryDotnetAsync(InstrumentationPack, arguments);

    private async Task<(int ExitCode, string Output, string Log)> TryDotnetAsync(Lazy<Task> package, string[] arguments)
    {
        await package.Value.WaitAsync(TestContext.Current.CancellationToken);
        var log = Path.Combine(Artifacts, $"{_logPrefix}-{++_commands}-{arguments[0]}.log");
        var exitCode = await RunAsync(Root, log, TestContext.Current.CancellationToken, arguments);
        return (exitCode, string.Join('\n', LoggedProcess.ReadLines(log)), log);
    }

    /// <summary>Like <c>dotnet dev.cs pack</c>, the package also holds the rewriter compiled ahead of time for this machine (where it is built ahead of time).</summary>
    private static async Task PackInstrumentationAsync()
    {
        string[] native = [];
        if (NativeTransformer.RuntimeIdentifier != null)
        {
            await NativeTransformer.PublishedAsync();
            native = [$"-p:RtdNativeTransformersDir={NativeTransformer.Directory}{Path.DirectorySeparatorChar}"];
        }

        await PackAsync(Path.Combine("src", "Instrumentation", "RealtimeDebugger.Instrumentation.csproj"), "RealtimeDebugger.Instrumentation", native);
    }

    private static async Task PackAsync(string project, string packageId, params string[] properties)
    {
        await CleanFeed.Value;

        // Delete what was extracted from the same version last time (if left, the old contents are used)
        Delete(Path.Combine(Packages, packageId.ToLowerInvariant()));

        // Packs the output of the build before the test (--no-build). The publish of the rewriter and of the tool is also made from that output
        var log = Path.Combine(Artifacts, $"pack-{packageId}.log");
        var exitCode = await RunAsync(RepositoryRoot(), log, CancellationToken.None,
        [
            "pack", Path.Combine(RepositoryRoot(), project),
            "--no-build", "--no-restore", "-c", Configuration, "-o", Feed,
            $"-p:Version={PackageVersion}", "-p:BuildProjectReferences=false", .. properties,
        ]);
        Assert.True(exitCode == 0, $"dotnet pack of {packageId} failed with exit code {exitCode} (log: {log})");
    }

    private static void Delete(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<int> RunAsync(string workingDirectory, string logPath, CancellationToken ct, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path) { WorkingDirectory = workingDirectory };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // The user is a person at a PC, also when these tests run in CI (there the marker does not instrument)
        foreach (var variable in new[] { "CI", "GITHUB_ACTIONS", "TF_BUILD" })
        {
            startInfo.Environment.Remove(variable);
        }

        await using var process = LoggedProcess.Start($"dotnet {arguments[0]}", startInfo, logPath);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TestTimeouts.DotnetCommand);
        return await process.WaitForExitAsync(timeout.Token);
    }

    /// <summary>This repository (the one that makes the package).</summary>
    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RealtimeDebugger.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("RealtimeDebugger.slnx not found above the test output.");
    }
}

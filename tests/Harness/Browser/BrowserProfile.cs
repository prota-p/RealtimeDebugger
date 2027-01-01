using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// Creates disposable Chrome profiles. Shared by the tests (<see cref="HeadlessBrowser"/>) and the development entry point (DevCli).
/// </summary>
/// <remarks>
/// <para>
/// Behind its startup, Chrome signs in to Windows to check whether the password is blank, and remembers the result in
/// <c>password_manager</c> of <c>Local State</c> in the profile. With a new profile it checks again on every start, and each time a sign-in failure is recorded
/// (if this continues, the account is locked out). There is no startup argument that stops it.
/// </para>
/// <para>
/// So let it check only once with a seed profile that is kept permanently, and copy the result to the disposable profile before starting.
/// When the password changes, Chrome checks again once and writes the new result, so it is brought back from the closed profile to the seed (<see cref="LearnFromAsync"/>).
/// Relies on a private setting of Chrome (tests/Harness/README.md「Practices」).
/// </para>
/// </remarks>
public static class BrowserProfile
{
    private const string LocalStateFileName = "Local State";
    private const string PasswordSection = "password_manager";
    private const string BlankCheckKey = "os_password_blank";
    private const string LastChangedKey = "os_password_last_changed";
    private const long LastChangedJitterMicroseconds = 60_000_000;

    private static readonly string SeedDirectory = Path.Combine(Path.GetTempPath(), "rtd-browser-seed");
    private static readonly string LockPath = SeedDirectory + ".lock";

    /// <summary>
    /// Creates a disposable profile and copies the check result of the seed. If there is no seed, creates it first (only then is one sign-in failure recorded).
    /// When the seed could not be created or has no result, returns an empty profile without copying (Chrome checks by itself).
    /// </summary>
    public static async Task<string> CreateDisposableAsync(string executablePath, CancellationToken cancellationToken)
    {
        var profileDirectory = Path.Combine(Path.GetTempPath(), "rtd-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);

        JsonNode? section;
        using (await AcquireLockAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!File.Exists(Path.Combine(SeedDirectory, LocalStateFileName)))
            {
                await CreateSeedAsync(executablePath, cancellationToken).ConfigureAwait(false);
            }

            section = ReadSection(SeedDirectory);
        }

        if (section is not null)
        {
            WriteSection(profileDirectory, section);
        }

        return profileDirectory;
    }

    /// <summary>
    /// If the check result of a closed disposable profile differs from the seed, updates the seed (remembers the result Chrome checked again after the password was changed).
    /// Call after the browser has written its settings and exited (<see cref="CdpClient.CloseBrowserAsync"/>).
    /// </summary>
    public static async Task LearnFromAsync(string profileDirectory, CancellationToken cancellationToken)
    {
        var section = ReadSection(profileDirectory);
        if (section is null)
        {
            return;
        }

        using (await AcquireLockAsync(cancellationToken).ConfigureAwait(false))
        {
            var seed = ReadSection(SeedDirectory);
            if (seed is null || PasswordChanged(seed, section))
            {
                WriteSection(SeedDirectory, section);
            }
        }
    }

    private static async Task CreateSeedAsync(string executablePath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(SeedDirectory);
        var cdpPort = FreePort();
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in BrowserLaunch.Arguments(cdpPort, SeedDirectory, headless: true, "about:blank"))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {executablePath}");
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await using var browser = await ConnectWhenReadyAsync(process, cdpPort, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TestTimeouts.BrowserSeedSettle, cancellationToken).ConfigureAwait(false);
            await browser.CloseBrowserAsync(cancellationToken).ConfigureAwait(false);
            await WaitForExitAsync(process).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        // Local State remains even when the check result was not written, so the seed is not recreated from the next time on (because a failure is recorded on every recreation).
        // In that case, start without copying (the same behavior as until now).
    }

    /// <summary>After asking the browser to close, waits for it to write its settings and exit. Kills it when the limit has passed.</summary>
    public static async Task WaitForExitAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TestTimeouts.BrowserClose);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the started browser opens its CDP endpoint, and connects to the browser-wide endpoint. The limit is <see cref="TestTimeouts.BrowserStartup"/>;
    /// it does not fail at the limit of one query (the 5 seconds of <see cref="CdpClient.ConnectToBrowserAsync"/>) (on a slow machine, one query partway through startup exceeds it).
    /// </summary>
    internal static async Task<CdpClient> ConnectWhenReadyAsync(Process process, int cdpPort, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TestTimeouts.BrowserStartup;
        while (true)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"The browser exited with code {process.ExitCode} before opening CDP on port {cdpPort} (is the port in use?).");
            }

            try
            {
                return await CdpClient.ConnectToBrowserAsync(cdpPort, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                && !cancellationToken.IsCancellationRequested
                && DateTimeOffset.UtcNow < deadline)
            {
                // Until startup finishes, either the connection cannot be made (refused), or the endpoint is open but returns no response (timeout of one query).
            }

            await Task.Delay(TestTimeouts.PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether the check result has changed. On every start, Chrome recalculates the time the password was changed (µs since 1601) from the OS and writes it,
    /// and the part finer than a second fluctuates. So that the fluctuation does not rewrite the seed, it counts as changed only when blank or not has changed, or when the time is off by more than 1 minute.
    /// </summary>
    private static bool PasswordChanged(JsonNode seed, JsonNode section)
    {
        if (seed[BlankCheckKey]?.ToJsonString() != section[BlankCheckKey]?.ToJsonString())
        {
            return true;
        }

        return !long.TryParse(seed[LastChangedKey]?.GetValue<string>(), out var seedChanged)
            || !long.TryParse(section[LastChangedKey]?.GetValue<string>(), out var sectionChanged)
            || Math.Abs(seedChanged - sectionChanged) > LastChangedJitterMicroseconds;
    }

    private static JsonNode? ReadSection(string profileDirectory)
    {
        var path = Path.Combine(profileDirectory, LocalStateFileName);
        try
        {
            var section = JsonNode.Parse(File.ReadAllText(path))?[PasswordSection];
            return section?[BlankCheckKey] is null ? null : section.DeepClone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Absent, broken, or partway through writing means no result (not copied, not remembered).
            return null;
        }
    }

    /// <summary>Replaces only <c>password_manager</c> of Local State (keeps the other settings).</summary>
    private static void WriteSection(string profileDirectory, JsonNode section)
    {
        var path = Path.Combine(profileDirectory, LocalStateFileName);
        JsonObject state;
        try
        {
            state = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            state = [];
        }

        state[PasswordSection] = section.DeepClone();
        File.WriteAllText(path, state.ToJsonString());
    }

    /// <summary>The seed is touched one at a time, across processes (if parallel collections or test processes create it at the same time, a failure is recorded on every creation).</summary>
    private static async Task<IDisposable> AcquireLockAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TestTimeouts.BrowserStartup;
        while (true)
        {
            try
            {
                return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TestTimeouts.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

using System.Diagnostics;

namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// Starts a headless browser (Chrome / Chromium) with a disposable profile, opens tabs, and returns a <see cref="CdpClient"/>.
/// No window appears. Operates only through CDP (opened by a startup option of the browser), so as not to create a back door for verification in the product code.
/// </summary>
internal sealed class HeadlessBrowser : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _profileDirectory;
    private readonly int _cdpPort;
    private CdpClient? _browserClient;
    private bool _disposed;

    private HeadlessBrowser(Process process, string profileDirectory, int cdpPort)
    {
        _process = process;
        _profileDirectory = profileDirectory;
        _cdpPort = cdpPort;
    }

    /// <summary>Starts the browser and waits until the CDP endpoint opens.</summary>
    public static async Task<HeadlessBrowser> StartAsync(string executablePath, int cdpPort, CancellationToken cancellationToken)
    {
        var profileDirectory = await BrowserProfile.CreateDisposableAsync(executablePath, cancellationToken).ConfigureAwait(false);

        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in BrowserLaunch.Arguments(cdpPort, profileDirectory, headless: true, "about:blank"))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {executablePath}");
        // The browser writes diagnostics to the standard output and standard error. If left unread, the pipes fill up and it stops, so keep discarding them.
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var started = new HeadlessBrowser(process, profileDirectory, cdpPort);
        try
        {
            started._browserClient = await BrowserProfile.ConnectWhenReadyAsync(process, cdpPort, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await started.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return started;
    }

    /// <summary>Opens the URL in a new tab and returns a <see cref="CdpClient"/> connected to that tab. <see cref="BrowserTab.DisposeAsync"/> closes the tab.</summary>
    public async Task<BrowserTab> OpenTabAsync(string url, CancellationToken cancellationToken)
    {
        var browser = _browserClient ?? throw new ObjectDisposedException(nameof(HeadlessBrowser));
        var targetId = await browser.CreateTargetAsync(url, cancellationToken).ConfigureAwait(false);
        var page = await CdpClient.ConnectToPageAsync(_cdpPort, targetId, cancellationToken).ConfigureAwait(false);

        return new BrowserTab(page, () => browser.CloseTargetAsync(targetId, CancellationToken.None));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var closedCleanly = false;
        if (_browserClient != null)
        {
            // Close without killing, to let it write its settings; if the result of the password check has changed, bring it back to the seed (BrowserProfile).
            try
            {
                await _browserClient.CloseBrowserAsync().ConfigureAwait(false);
                closedCleanly = true;
            }
            catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException or ObjectDisposedException)
            {
                // If the browser has crashed first, there is just no peer to close. Clean up below.
            }

            await _browserClient.DisposeAsync().ConfigureAwait(false);
        }

        if (!_process.HasExited)
        {
            if (closedCleanly)
            {
                await BrowserProfile.WaitForExitAsync(_process).ConfigureAwait(false);
            }
            else
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().ConfigureAwait(false);
            }
        }

        _process.Dispose();
        if (closedCleanly)
        {
            await BrowserProfile.LearnFromAsync(_profileDirectory, CancellationToken.None).ConfigureAwait(false);
        }

        DeleteProfile();
    }

    private void DeleteProfile()
    {
        try
        {
            Directory.Delete(_profileDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A child process may still be holding files. If the deletion fails, it only stays in the temporary folder, and the next start uses another folder.
        }
    }
}

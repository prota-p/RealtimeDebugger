using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Opens the UI in the default browser.</summary>
internal static class BrowserLauncher
{
    /// <summary>
    /// Writes the URL with the Access Token to the terminal (a human can click it to open when the browser did not open, or to open in another browser).
    /// When the output goes to a file or a pipe (started in the background, redirected to a log), the value is not written, only where the value is and how to open.
    /// true if the URL with the value was written.
    /// </summary>
    /// <param name="tokenFilePath">File the value was written to (named in the guidance on how to open. Not the value itself).</param>
    /// <remarks>Does not go through the logger (the logger also writes to the log file).</remarks>
    public static bool WriteUrlToTerminal(string url, string accessToken, string tokenFilePath, TextWriter terminal, bool isOutputRedirected)
    {
        if (isOutputRedirected)
        {
            terminal.WriteLine(
                $"To open the UI, add ?{UiPortAccessPolicy.TokenQueryName}=<token> to the URL; the token is the \"token\" in {tokenFilePath} (see .rtd/SKILL.md, \"Access Token\").");
            return false;
        }

        terminal.WriteLine($"Open the UI (the URL carries this run's access token; do not share it): {UiPortAccessPolicy.UrlWithToken(url, accessToken)}");
        return true;
    }

    /// <summary>Opens with the URL that has the Access Token. Startup continues even if it cannot be opened (the URL without the value is in the log, so it can be opened by hand).</summary>
    /// <param name="url">URL of the UI (does not contain the value. Only this one goes to the log).</param>
    public static void Open(string url, string accessToken, ILogger logger)
    {
        try
        {
            var urlWithToken = UiPortAccessPolicy.UrlWithToken(url, accessToken);
            var startInfo = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(urlWithToken) { UseShellExecute = true }
                : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", urlWithToken) { UseShellExecute = false };
            using var _ = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            // The exception message may contain the startup argument (the URL with the value), so only the type of the exception is written.
            logger.LogWarning(
                "Could not open the browser ({Error}). Open {Url} manually with ?token=<token> (see the access token file).",
                ex.GetType().Name, url);
        }
    }
}

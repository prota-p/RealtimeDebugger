using System.Diagnostics;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.DevCli;

/// <summary>Waits until a started server answers.</summary>
internal static class HttpWait
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Waits until the URL returns 2xx (redirects are followed with cookies). false if the limit passes or the process being waited for exits first.
    /// </summary>
    /// <remarks>The URL can contain the Access Token, so the caller outputs the URL without the value.</remarks>
    public static async Task<bool> UntilOkAsync(string url, TimeSpan limit, Process server, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = RequestTimeout };
        return await UntilAsync(limit, server, async () =>
        {
            using var response = await http.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode;
        }, cancellationToken);
    }

    /// <summary>
    /// Waits until the debugger writes the Access Token file and the Control API (<c>/api/runs</c>) returns 200 with that value, then returns the file.
    /// null if the limit passes or the process being waited for exits first.
    /// </summary>
    /// <remarks>The file is written after the observation endpoint starts listening. Even if an old file for the same port remains, the Control API does not return 200 for its value, so the wait continues.</remarks>
    public static async Task<AccessTokenFile?> UntilControlApiAsync(int port, TimeSpan limit, Process server, CancellationToken cancellationToken)
    {
        AccessTokenFile? answered = null;
        await UntilAsync(limit, server, async () =>
        {
            if (AccessTokenFile.TryRead(port) is not { } file)
            {
                return false;
            }

            using var http = file.CreateHttpClient(RequestTimeout);
            using var response = await http.GetAsync("/api/runs", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            answered = file;
            return true;
        }, cancellationToken);
        return answered;
    }

    private static async Task<bool> UntilAsync(TimeSpan limit, Process server, Func<Task<bool>> answered, CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();

        while (Stopwatch.GetElapsedTime(startedAt) < limit && !server.HasExited)
        {
            try
            {
                if (await answered())
                {
                    return true;
                }
            }
            catch (HttpRequestException)
            {
                // Cannot connect until the endpoint is open.
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // HttpClient.Timeout surfaces as TaskCanceledException. Wait again until the limit.
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        return false;
    }
}

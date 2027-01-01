using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace RealtimeDebugger.Tests.Harness.Debugger;

/// <summary>
/// Calls the Control API of a started debugger (the Access Token is read from <see cref="AccessTokenFile"/>). Connection failures are retried, because Kestrel may not be open yet right after startup.
/// </summary>
internal static class AppControlApi
{
    /// <param name="port">The Observation port of the debugger (the Control API is <c>/api</c> on the same endpoint).</param>
    public static Task PutAsync(int port, string path, string json, CancellationToken ct)
        => SendAsync(port, () => new HttpRequestMessage(HttpMethod.Put, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, ct);

    /// <param name="port">The Observation port of the debugger (the Control API is <c>/api</c> on the same endpoint).</param>
    public static Task DeleteAsync(int port, string path, CancellationToken ct)
        => SendAsync(port, () => new HttpRequestMessage(HttpMethod.Delete, path), ct);

    /// <summary>
    /// Waits until all <paramref name="buildIds"/> of the run have finished applying the current configuration revision (<c>revision</c> of <c>GET /api/config/observation</c>) (reads <c>appliedReports</c>).
    /// Statement executions that start after this returns are observed with that configuration. Call it after placing the configuration and before sending input.
    /// </summary>
    /// <param name="port">The Observation port of the debugger (the Control API is <c>/api</c> on the same endpoint).</param>
    public static Task WaitForObservationConfigurationAppliedAsync(int port, Guid runId, IReadOnlyCollection<Guid> buildIds, CancellationToken ct)
        => WaitForObservationConfigurationAppliedAsync(
            port,
            _ => Task.FromResult<(Guid, IReadOnlyCollection<Guid>)?>((runId, buildIds)),
            $"run {runId}",
            ct);

    /// <summary>
    /// Looks up the run of <paramref name="processId"/> with <c>GET /api/runs</c>, and waits until all builds registered in the run have finished applying the current configuration revision.
    /// </summary>
    /// <param name="port">The Observation port of the debugger (the Control API is <c>/api</c> on the same endpoint).</param>
    public static Task WaitForObservationConfigurationAppliedAsync(int port, int processId, CancellationToken ct)
        => WaitForObservationConfigurationAppliedAsync(
            port,
            async http =>
            {
                using var runs = JsonDocument.Parse(await http.GetStringAsync("/api/runs", ct));
                foreach (var run in runs.RootElement.GetProperty("runs").EnumerateArray())
                {
                    if (run.GetProperty("processId") is { ValueKind: JsonValueKind.Number } pid && pid.GetInt32() == processId)
                    {
                        return (run.GetProperty("runId").GetGuid(),
                            [.. run.GetProperty("projects").EnumerateArray().Select(project => project.GetProperty("buildId").GetGuid())]);
                    }
                }

                return null;
            },
            $"the run of process {processId}",
            ct);

    // tests/Harness does not reference Observation (it is the layer of tools that start processes), so read the JSON fields without using the response types.
    private static async Task WaitForObservationConfigurationAppliedAsync(
        int port,
        Func<HttpClient, Task<(Guid RunId, IReadOnlyCollection<Guid> BuildIds)?>> resolveTarget,
        string target,
        CancellationToken ct)
    {
        using var http = await AccessTokenFile.CreateHttpClientAsync(port, ct);
        await TestWait.UntilAsync(
            async () =>
            {
                if (await resolveTarget(http) is not { } resolved)
                {
                    return "run not registered";
                }

                using var configuration = JsonDocument.Parse(await http.GetStringAsync("/api/config/observation", ct));
                var revision = configuration.RootElement.GetProperty("revision").GetInt64();
                var applied = configuration.RootElement.GetProperty("appliedReports").EnumerateArray()
                    .Where(report => report.GetProperty("runId").GetGuid() == resolved.RunId)
                    .ToDictionary(report => report.GetProperty("buildId").GetGuid(), report => report.GetProperty("revision").GetInt64());
                return string.Join(
                    ", ",
                    resolved.BuildIds
                        .Where(buildId => !applied.TryGetValue(buildId, out var appliedRevision) || appliedRevision < revision)
                        .Select(buildId => $"{buildId}={(applied.TryGetValue(buildId, out var appliedRevision) ? appliedRevision : -1)} < {revision}"));
            },
            pending => pending.Length == 0,
            $"every build of {target} applied the current configuration revision (last observed = builds still behind)",
            ct);
    }

    private static async Task SendAsync(int port, Func<HttpRequestMessage> createRequest, CancellationToken ct)
    {
        using var http = await AccessTokenFile.CreateHttpClientAsync(port, ct);
        HttpResponseMessage? response = null;
        await TestWait.UntilAsync(
            async () =>
            {
                try
                {
                    using var request = createRequest();
                    response = await http.SendAsync(request, ct);
                    return true;
                }
                catch (HttpRequestException)
                {
                    return false;
                }
            },
            "the app's Control API accepted a connection",
            ct);

        using (response)
        {
            if (!response!.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Control API returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
            }
        }
    }
}

using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ControlApi;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>
/// The HTTP surface of the shutdown request (<c>POST /api/shutdown</c>): passes it to a host that has a way to stop (a subscriber), rejects it if there is none, rejects it if the body is not JSON.
/// Needs no debuggee, so it runs on a dedicated port (serial within the class).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ShutdownControlApiE2ETests
{
    [Fact]
    public async Task Shutdown_ShouldReturnAcceptedAndRaiseEvent_WhenHostSubscribes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ShutdownControlApi });
        var requested = 0;
        host.ShutdownRequested += () => Interlocked.Increment(ref requested);
        await host.StartAsync(ct);
        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ShutdownControlApi, ct);

        var response = await http.PostAsync("/api/shutdown", JsonContent.Create(new { }), ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await TestWait.UntilAsync(() => Volatile.Read(ref requested) == 1, "ShutdownRequested raised after the response", ct);
    }

    [Fact]
    public async Task Shutdown_ShouldReturnNotImplemented_WhenNoHostSubscribes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ShutdownControlApi });
        await host.StartAsync(ct);
        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ShutdownControlApi, ct);

        var response = await http.PostAsync("/api/shutdown", JsonContent.Create(new { }), ct);

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ControlApiErrorResponse>(ControlApiJson.Options, ct);
        Assert.Contains("does not stop", error?.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text/plain")]
    public async Task Shutdown_ShouldRejectWithoutRaising_WhenBodyIsNotJsonObject(string? contentType)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ShutdownControlApi });
        var requested = 0;
        host.ShutdownRequested += () => Interlocked.Increment(ref requested);
        await host.StartAsync(ct);
        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ShutdownControlApi, ct);

        // Forms that a page of another site can send without a preflight (no body, text/plain)
        HttpContent? content = contentType == null ? null : new StringContent("{}", Encoding.UTF8, contentType);
        var response = await http.PostAsync("/api/shutdown", content, ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("content-type", string.Join(",", response.Headers.GetValues(LocalOrigin.RejectedHeader)));
        Assert.Equal(0, Volatile.Read(ref requested));
    }

    /// <summary>Even a JSON body is rejected if it is not an object (the check in front of the endpoint looks only at the format).</summary>
    [Fact]
    public async Task Shutdown_ShouldRejectWithoutRaising_WhenJsonIsNotObject()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ShutdownControlApi });
        var requested = 0;
        host.ShutdownRequested += () => Interlocked.Increment(ref requested);
        await host.StartAsync(ct);
        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ShutdownControlApi, ct);

        var response = await http.PostAsync("/api/shutdown", new StringContent("[]", Encoding.UTF8, "application/json"), ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Volatile.Read(ref requested));
    }
}

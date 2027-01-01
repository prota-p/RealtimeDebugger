using System.Net;
using System.Net.WebSockets;
using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Browser.Support;
using static RealtimeDebugger.Tests.Browser.Support.UiPortGuardHost;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// Tests the guards of the UI endpoint for the page a relay serves (<c>--allowed-origin</c>), over HTTP against the real host assembly (<see cref="DebuggerApp"/>).
/// </summary>
/// <remarks>
/// The debugger sees every relayed request as coming from the relay on the same PC, so the Origin the browser sent is the only thing that tells the relayed page
/// from another page of the same name. The requests here carry the headers a relay passes on (Origin as the browser sent it, Host as the outward name).
/// </remarks>
[Trait("Category", "Integration")]
[Collection(UiPortGuardHost.Collection)]
public sealed class UiPortRelayOriginTests
{
    /// <summary>A value of <c>--allowed-origin</c> as the startup options hold it (the port is always written).</summary>
    private const string RelayOrigin = "https://mypc.tailnet.ts.net:443";

    /// <summary>Positive control: the page a relay serves (the same scheme, name and port, however the default port and the case are written) can start a circuit.</summary>
    [Theory]
    [InlineData(RelayOrigin, "https://mypc.tailnet.ts.net")]
    [InlineData(RelayOrigin, "https://mypc.tailnet.ts.net:443")]
    [InlineData(RelayOrigin, "https://MyPc.Tailnet.ts.net")]
    [InlineData("https://mypc.tailnet.ts.net:8443", "https://mypc.tailnet.ts.net:8443")]
    [InlineData(RelayOrigin + ";http://mypc.local:8080", "http://mypc.local:8080")]
    public async Task Circuit_ShouldBeNegotiated_WhenOriginIsAllowedOrigin(string allowedOrigins, string origin)
    {
        await using var host = await StartAsync(allowedOrigins);

        var response = await host.Http.SendAsync(Negotiate(origin), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(host.AccessLines);
    }

    /// <summary>
    /// For a page on another port or scheme of the relay's name (another server of the user's PC that the relay also serves), the browser attaches the cookie,
    /// as it does for another port of localhost. Only the scheme and port of the Origin can tell them apart.
    /// </summary>
    [Theory]
    [Trait("Threat", "ui-circuit")]
    [InlineData("https://mypc.tailnet.ts.net:8443")]
    [InlineData("http://mypc.tailnet.ts.net")]
    [InlineData("http://mypc.tailnet.ts.net:443")]
    [InlineData("https://other.tailnet.ts.net")]
    public async Task Circuit_ShouldBeRejected_WhenOriginIsAnotherPortOrSchemeOfAllowedOrigin(string origin)
    {
        await using var host = await StartAsync(RelayOrigin);

        var response = await host.Http.SendAsync(Negotiate(origin), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
    }

    [Fact]
    [Trait("Threat", "ui-circuit")]
    public async Task CircuitWebSocket_ShouldBeRejectedBeforeUpgrade_WhenOriginIsAnotherPortOfAllowedOrigin()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(RelayOrigin);
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Origin", "https://mypc.tailnet.ts.net:8443");
        socket.Options.SetRequestHeader("Cookie", $"rtd-token-{UiPort}={host.AccessToken}");

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri($"ws://localhost:{UiPort}/_blazor?id=x"), ct));

        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        var reason = socket.HttpResponseHeaders?
            .FirstOrDefault(header => string.Equals(header.Key, LocalOrigin.RejectedHeader, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault();
        Assert.Equal("origin", reason);
    }

    [Fact]
    [Trait("Threat", "client-log")]
    public async Task ClientLog_ShouldBeRejected_WhenOriginIsAnotherPortOfAllowedOrigin()
    {
        await using var host = await StartAsync(RelayOrigin);

        var response = await host.Http.SendAsync(
            ClientLog("https://mypc.tailnet.ts.net:8443", "application/json", "{\"kind\":\"error\"}"),
            TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
        Assert.Empty(host.BrowserLines);
    }

    /// <summary>
    /// A mistyped <c>--allowed-origin</c> gives a page that opens but cannot connect. The log names the Origin that was rejected and the option to start with.
    /// One value is written once, and only a few values are written: a page on another port sends as many requests and ports as it likes.
    /// </summary>
    [Fact]
    public async Task RejectedOrigin_ShouldBeLoggedOncePerValue_WhenItsNameIsAllowed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(RelayOrigin);

        for (var repeat = 0; repeat < 2; repeat++)
        {
            await host.Http.SendAsync(Negotiate("https://mypc.tailnet.ts.net:8443"), ct);
            await host.Http.SendAsync(Negotiate("http://evil.example"), ct);
            await host.Http.SendAsync(Negotiate("http://localhost:5074"), ct);
        }

        var line = Assert.Single(host.AccessLines);
        Assert.Contains("--allowed-origin https://mypc.tailnet.ts.net:8443", line, StringComparison.Ordinal);

        for (var port = 9000; port < 9020; port++)
        {
            await host.Http.SendAsync(Negotiate($"https://mypc.tailnet.ts.net:{port}"), ct);
        }

        Assert.Equal(8, host.AccessLines.Length);
    }

    /// <summary>
    /// The Host a relay passes on is the name of the allowed origin (whatever its port: a relay may rewrite it), or localhost. Another name is still rejected,
    /// which is what closes DNS rebinding.
    /// </summary>
    [Theory]
    [Trait("Threat", "ui-reach")]
    [InlineData(RelayOrigin, "mypc.tailnet.ts.net", HttpStatusCode.OK)]
    [InlineData(RelayOrigin, "mypc.tailnet.ts.net:8443", HttpStatusCode.OK)]
    [InlineData(RelayOrigin, "other.tailnet.ts.net", HttpStatusCode.BadRequest)]
    [InlineData("http://100.64.0.7:8080", "100.64.0.7:8080", HttpStatusCode.OK)]
    [InlineData("http://[fd7a:115c:a1e0::7]:8080", "[fd7a:115c:a1e0::7]:8080", HttpStatusCode.OK)]
    public async Task Page_ShouldFollowAllowedOriginName_WhenHostIsNotLocal(string allowedOrigin, string hostHeader, HttpStatusCode expected)
    {
        Assert.True(LocalOrigin.TryNormalize(allowedOrigin, out var normalized));
        await using var host = await StartAsync(normalized);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = hostHeader;

        var response = await host.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }
}

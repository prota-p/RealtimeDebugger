using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;
using static RealtimeDebugger.Tests.Browser.Support.UiPortGuardHost;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// Tests the guards of the UI endpoint over HTTP against the real host assembly (<see cref="DebuggerApp"/>).
/// </summary>
/// <remarks>
/// A page of another site cannot reach the circuit (`/_blazor`) or client-log; an outside Host is rejected; a response has 1 CSP; client-log writes only JSON, in 1 line; a request without the Access Token cookie
/// is rejected (<c>?token=</c> moves it to the cookie). Positive controls (requests that should pass) are sent with the cookie the browser has after <c>?token=</c>.
/// Needs no browser (makes and sends the headers a browser sends, not the browser's JS). Placed here because only this layer can reference the host assembly.
/// Runs on dedicated ports (serial within the collection).
/// </remarks>
[Trait("Category", "Integration")]
[Collection(UiPortGuardHost.Collection)]
public sealed class UiPortGuardTests
{
    private const string OtherSite = "http://evil.example";

    [Fact]
    [Trait("Threat", "ui-circuit")]
    public async Task Circuit_ShouldBeRejected_WhenOriginIsOtherSite()
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Negotiate(OtherSite), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
    }

    /// <summary>
    /// For a page on another port of localhost (an app under development, a Blazor WebAssembly debuggee), the browser attaches the cookie
    /// (cookies are not separated by port, and <c>SameSite=Strict</c> also treats another port as the same site). Only the port of the Origin can tell them apart.
    /// </summary>
    [Theory]
    [Trait("Threat", "ui-circuit")]
    [InlineData("http://localhost:5074")]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("http://localhost")]
    [InlineData("https://localhost:5207")]
    public async Task Circuit_ShouldBeRejected_WhenOriginIsAnotherLocalPort(string origin)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Negotiate(origin), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
    }

    [Fact]
    [Trait("Threat", "ui-circuit")]
    public async Task CircuitWebSocket_ShouldBeRejectedBeforeUpgrade_WhenOriginIsAnotherLocalPort()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync();
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Origin", "http://localhost:5074");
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
    public async Task ClientLog_ShouldBeRejected_WhenOriginIsAnotherLocalPort()
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(
            ClientLog("http://localhost:5074", "application/json", "{\"kind\":\"error\"}"),
            TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
        Assert.Empty(host.BrowserLines);
    }

    /// <summary>Positive control: the same page (localhost forms on its own port) can start a circuit. The page a relay serves is in <see cref="UiPortRelayOriginTests"/>.</summary>
    [Theory]
    [InlineData("http://localhost:5207")]
    [InlineData("http://127.0.0.1:5207")]
    [InlineData("http://[::1]:5207")]
    public async Task Circuit_ShouldBeNegotiated_WhenOriginIsOwnPage(string origin)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Negotiate(origin), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The path that skips negotiate and directly opens the circuit's WebSocket is also rejected before the upgrade.</summary>
    [Fact]
    [Trait("Threat", "ui-circuit")]
    public async Task CircuitWebSocket_ShouldBeRejectedBeforeUpgrade_WhenOriginIsOtherSite()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync();
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Origin", OtherSite);

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri($"ws://localhost:{UiPort}/_blazor?id=x"), ct));

        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        var reason = socket.HttpResponseHeaders?
            .FirstOrDefault(header => string.Equals(header.Key, LocalOrigin.RejectedHeader, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault();
        Assert.Equal("origin", reason);
    }

    [Fact]
    [Trait("Threat", "client-log")]
    public async Task ClientLog_ShouldBeRejected_WhenOriginIsOtherSite()
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(ClientLog(OtherSite, "text/plain", "x"), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "origin");
        Assert.Empty(host.BrowserLines);
    }

    /// <summary>A form that a page of another site can send without a preflight (<c>text/plain</c>) is not accepted even from the same page.</summary>
    [Fact]
    [Trait("Threat", "client-log")]
    public async Task ClientLog_ShouldRejectNonJsonBody()
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(ClientLog(origin: null, "text/plain", "{}"), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.UnsupportedMediaType, "content-type");
        Assert.Empty(host.BrowserLines);
    }

    /// <summary>Does not let line breaks make a fake line: readable JSON is compacted, and an unreadable body is written as a JSON string. Also serves as a positive control (JSON is accepted).</summary>
    [Theory]
    [Trait("Threat", "client-log")]
    [InlineData("{\n\"kind\": \"error\",\n\"detail\": \"boom\"\n}", "Browser exception: {\"kind\":\"error\",\"detail\":\"boom\"}")]
    [InlineData("oops\n[ERR] fake line", "Browser console: \"oops\\n[ERR] fake line\"")]
    public async Task ClientLog_ShouldWriteOneLine(string body, string expected)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(ClientLog(origin: null, "application/json", body), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([expected], host.BrowserLines);
    }

    /// <summary>A page has only 1 CSP, which stops scripts that are not bundled and frames of other sites (not duplicated with Blazor's default CSP).</summary>
    [Fact]
    [Trait("Threat", "ui-framing")]
    [Trait("Threat", "value-rendering")]
    public async Task Page_ShouldCarryOneContentSecurityPolicy()
    {
        await using var host = await StartAsync();

        var response = await host.Http.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", policy);
        Assert.Contains("script-src 'self';", policy);
    }

    /// <summary>Host filtering rejects DNS rebinding, which makes another name point at localhost, and <c>0.0.0.0</c>, which points at all addresses.</summary>
    [Theory]
    [Trait("Threat", "ui-reach")]
    [InlineData("evil.example")]
    [InlineData("0.0.0.0")]
    public async Task Page_ShouldBeRejected_WhenHostIsNotLocal(string hostName)
    {
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = $"{hostName}:{UiPort}";

        var response = await host.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("Threat", "ui-reach")]
    public async Task UiPort_ShouldNotListenOnNonLoopbackAddress()
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (address == null)
        {
            Assert.Skip("This machine has no non-loopback IPv4 address.");
        }

        await using var host = await StartAsync();
        using var client = new TcpClient();

        var error = await Assert.ThrowsAsync<SocketException>(async () => await client.ConnectAsync(address, UiPort, TestContext.Current.CancellationToken));

        Assert.Equal(SocketError.ConnectionRefused, error.SocketErrorCode);
    }

    /// <summary>The token check rejects a request without the cookie anywhere on the endpoint (page, static asset, circuit, client-log).</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData("page")]
    [InlineData("static-asset")]
    [InlineData("negotiate")]
    [InlineData("client-log")]
    public async Task UiPort_ShouldRejectWithoutTokenCookie(string kind)
    {
        await using var host = await StartAsync();

        var response = await host.Anonymous.SendAsync(Request(kind), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Unauthorized, "token");
        Assert.Empty(host.BrowserLines);
    }

    /// <summary>Positive control: the same request with the correct cookie reaches the endpoint.</summary>
    [Theory]
    [InlineData("page", HttpStatusCode.OK)]
    [InlineData("static-asset", HttpStatusCode.OK)]
    [InlineData("negotiate", HttpStatusCode.OK)]
    [InlineData("client-log", HttpStatusCode.NoContent)]
    public async Task UiPort_ShouldReach_WithTokenCookie(string kind, HttpStatusCode expected)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Request(kind), TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.False(response.Headers.Contains(LocalOrigin.RejectedHeader));
    }

    /// <summary>A cookie with a wrong value, or a cookie with the name of a debugger on another port (the value is correct), does not pass.</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(false, "not-the-access-token")]
    [InlineData(true, null)]
    public async Task Page_ShouldBeRejected_WhenCookieIsWrongOrForOtherPort(bool otherPort, string? value)
    {
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", $"rtd-token-{(otherPort ? UiPort + 1 : UiPort)}={value ?? host.AccessToken}");

        var response = await host.Anonymous.SendAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Unauthorized, "token");
    }

    /// <summary>A <c>?token=</c> with a wrong value, an empty value, or given twice is rejected without moving it to the cookie.</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData("token=not-the-access-token")]
    [InlineData("token=")]
    [InlineData("token={token}&token={token}")]
    public async Task TokenQuery_ShouldBeRejected_WhenValueIsWrong(string query)
    {
        await using var host = await StartAsync();

        var response = await host.Anonymous.GetAsync("/?" + query.Replace("{token}", host.AccessToken, StringComparison.Ordinal), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Unauthorized, "token");
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    /// <summary>
    /// A correct <c>?token=</c> moves to an HttpOnly, <c>SameSite=Strict</c> cookie (with the UI port in its name), and redirects to the same URL without the value (other queries are kept).
    /// The redirect target can be opened with that cookie.
    /// </summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task TokenQuery_ShouldMoveToCookie_AndRedirectWithoutToken()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync();

        var response = await host.Anonymous.GetAsync($"/?focus=abc&token={host.AccessToken}&x=1", ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location?.OriginalString;
        Assert.Equal("/?focus=abc&x=1", location);
        var setCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var attributes = setCookie.Split(';', StringSplitOptions.TrimEntries);
        Assert.Equal($"rtd-token-{UiPort}={host.AccessToken}", attributes[0]);
        Assert.Contains("httponly", attributes, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", attributes, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("path=/", attributes, StringComparer.OrdinalIgnoreCase);

        using var followed = new HttpRequestMessage(HttpMethod.Get, location);
        followed.Headers.Add("Cookie", attributes[0]);
        var page = await host.Anonymous.SendAsync(followed, ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    /// <summary>Even when the path has the form <c>//name/</c>, the redirect target does not become another site (only within this endpoint).</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task TokenQuery_ShouldRedirectWithinThisSite_WhenPathLooksLikeOtherSite()
    {
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://localhost:{UiPort}//evil.example/?token={host.AccessToken}"));

        var response = await host.Anonymous.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith("/", location);
        Assert.False(location.StartsWith("//", StringComparison.Ordinal), $"Location: {location}");
        Assert.Equal("localhost", new Uri(new Uri($"http://localhost:{UiPort}/"), location).Host);
    }

    /// <summary>The body of a 401 is also returned to a peer that does not know the value, so it has neither the value nor the absolute path of the file's storage location (only how to reopen).</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task Unauthorized_ShouldNotRevealTokenOrItsLocation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync();

        var response = await host.Anonymous.GetAsync("/", ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        AssertRejected(response, HttpStatusCode.Unauthorized, "token");
        Assert.Contains("?token=", body, StringComparison.Ordinal);
        Assert.DoesNotContain(host.AccessToken, body, StringComparison.Ordinal);
        Assert.DoesNotContain(AccessTokenFile.Directory(), body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The file of a host with the UI has the UI's URL (without the value).</summary>
    [Fact]
    public async Task TokenFile_ShouldCarryUiUrl()
    {
        await using var host = await StartAsync();

        var file = await AccessTokenFile.WaitAsync(TestPorts.UiPortGuardObservation, TestContext.Current.CancellationToken);

        Assert.Equal($"http://localhost:{UiPort}/", file.UiUrl);
        Assert.Equal($"http://127.0.0.1:{TestPorts.UiPortGuardObservation}/api", file.ControlApiUrl);
        Assert.Equal(Environment.ProcessId, file.Pid);
    }

    private static HttpRequestMessage Request(string kind) => kind switch
    {
        "page" => new HttpRequestMessage(HttpMethod.Get, "/"),
        "static-asset" => new HttpRequestMessage(HttpMethod.Get, "/_framework/blazor.web.js"),
        "negotiate" => Negotiate("http://localhost:5207"),
        "client-log" => ClientLog(origin: null, "application/json", "{\"kind\":\"error\"}"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The start of the debugger turns on instrumentation in its `.rtd` (what is written and what is kept is in the unit tests of RtdDirectory). Placed here because this layer can start the host without a browser.</summary>
    [Fact]
    public async Task Start_ShouldPlaceTheMarkerThatTurnsOnInstrumentation()
    {
        await using var host = await StartAsync();

        Assert.True(File.Exists(Path.Combine(host.RootPath, ".rtd", "instrument.props")));
    }
}

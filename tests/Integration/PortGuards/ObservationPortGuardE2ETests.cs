using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Integration.PortGuards;

/// <summary>
/// Starts the observation endpoints (`/ws` for debuggees and `/api` of the Control API) on a real port, and checks that pages of other sites, LAN devices, endless
/// messages and Control API requests without the Access Token are rejected, and how the token file is placed. The reason mark (<see cref="LocalOrigin.RejectedHeader"/>) confirms that it was that check that rejected.
/// Needs no debuggee, so it runs on a dedicated port (serial within the class).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ObservationPortGuardE2ETests
{
    private const int Port = TestPorts.ObservationPortGuard;

    [Fact]
    [Trait("Threat", "ws-cross-site")]
    public async Task WebSocket_ShouldBeRejectedBeforeUpgrade_WhenOriginIsOtherSite()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var socket = CreateSocket("http://evil.example");

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri(TestPorts.WebSocketUrl(Port)), ct));

        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        Assert.Equal("origin", RejectedReason(socket));
    }

    /// <summary>Positive control: a native debuggee (no Origin) and a page on another port of localhost (a Blazor WebAssembly debuggee) can connect.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("http://localhost:5173")]
    public async Task WebSocket_ShouldBeAccepted_WhenOriginIsAbsentOrLocal(string? origin)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var socket = CreateSocket(origin);

        await socket.ConnectAsync(new Uri(TestPorts.WebSocketUrl(Port)), ct);

        Assert.Equal(WebSocketState.Open, socket.State);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct);
    }

    /// <summary>
    /// A <c>fetch</c> from a browser page is rejected by Origin even when the body format is correct (no shutdown happens). The same for other sites and for a page
    /// on another port of localhost (an app under development).
    /// </summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [InlineData("http://evil.example")]
    [InlineData("http://localhost:5173")]
    public async Task ControlApi_ShouldRejectWithoutRaising_WhenOriginIsPresent(string origin)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        var requested = 0;
        host.ShutdownRequested += () => Interlocked.Increment(ref requested);
        // Rejected by Origin even with the correct Access Token (before the token check).
        using var http = await AccessTokenFile.CreateHttpClientAsync(Port, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/shutdown")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", origin);

        var response = await http.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("origin", string.Join(",", response.Headers.GetValues(LocalOrigin.RejectedHeader)));
        Assert.Equal(0, Volatile.Read(ref requested));
    }

    /// <summary>The Control API rejects a request that does not have the Access Token of this launch as Bearer, both with no value and with a wrong value, with 401 and the reason mark <c>token</c>.</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(null)]
    [InlineData("not-the-access-token")]
    public async Task ControlApi_ShouldReturnUnauthorized_WithoutCorrectToken(string? token)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Port}") };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs");
        if (token != null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        var response = await http.SendAsync(request, ct);

        AssertUnauthorized(response);
    }

    /// <summary>Positive control: it answers when the value in the file is attached as Bearer.</summary>
    [Fact]
    public async Task ControlApi_ShouldAnswer_WithTokenFromFile()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var http = await AccessTokenFile.CreateHttpClientAsync(Port, ct);

        var response = await http.GetAsync("/api/runs", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>URLs remain in logs and history, so the Control API does not accept even the correct value in the query.</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task ControlApi_ShouldReturnUnauthorized_WhenTokenIsOnlyInQuery()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Port}") };

        var response = await http.GetAsync("/api/runs?token=" + Uri.EscapeDataString(host.AccessToken), ct);

        AssertUnauthorized(response);
    }

    /// <summary>
    /// The file exists after the start, and the 4 documented items (value, Control API URL, UI URL, pid) can be read with the Harness parts. It is gone after the stop.
    /// In a launch without the UI (equivalent to <c>--no-ui</c>), the UI URL is null.
    /// </summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(null)]
    [InlineData("http://localhost:5100/")]
    public async Task TokenFile_ShouldExistWhileRunning_AndBeDeletedOnStop(string? uiUrl)
    {
        var ct = TestContext.Current.CancellationToken;
        var host = new DebuggerHost(new DebuggerHostOptions { Port = Port, UiUrl = uiUrl });
        await using (host)
        {
            await host.StartAsync(ct);

            var file = AccessTokenFile.TryRead(Port);

            Assert.NotNull(file);
            Assert.Equal(host.AccessToken, file.Token);
            Assert.Equal($"http://127.0.0.1:{Port}/api", file.ControlApiUrl);
            Assert.Equal(uiUrl, file.UiUrl);
            Assert.Equal(Environment.ProcessId, file.Pid);
        }

        Assert.False(File.Exists(AccessTokenFile.PathOf(Port)));
    }

    /// <summary>
    /// Even when a second one is started on the same port and fails because the port is in use, the file of the first remains (the second does not write it because it is before listen, and does not delete it because it is not its own value),
    /// and the value of the first keeps passing.
    /// </summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task TokenFile_ShouldSurvive_WhenSecondHostFailsOnSamePort()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var first = await StartHostAsync(ct);

        await using (var second = new DebuggerHost(new DebuggerHostOptions { Port = Port }))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => second.StartAsync(ct));
        }

        var file = AccessTokenFile.TryRead(Port);
        Assert.NotNull(file);
        Assert.Equal(first.AccessToken, file.Token);
        using var http = file.CreateHttpClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/runs", ct)).StatusCode);
    }

    /// <summary>A peer that keeps sending fragments without the end mark is cut off at the limit (it must not exhaust the memory).</summary>
    [Fact]
    [Trait("Threat", "ws-message-size")]
    public async Task WebSocket_ShouldBeClosedAsTooBig_WhenMessageExceedsLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(ct);
        using var socket = CreateSocket(origin: null);
        await socket.ConnectAsync(new Uri(TestPorts.WebSocketUrl(Port)), ct);

        var chunk = new byte[1024 * 1024];
        try
        {
            for (var sent = 0; sent <= WebSocketMessageBroker.MaxMessageBytes + chunk.Length; sent += chunk.Length)
            {
                await socket.SendAsync(chunk, WebSocketMessageType.Binary, endOfMessage: false, ct);
            }
        }
        catch (WebSocketException)
        {
            // The peer closed first. The close reason is read below.
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TestTimeouts.Condition);
        var buffer = new byte[256];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token);
        }
        while (result.MessageType != WebSocketMessageType.Close);

        Assert.Equal(WebSocketCloseStatus.MessageTooBig, result.CloseStatus);
    }

    /// <summary>By default (debuggees on another PC are not accepted), no endpoint is open on the LAN or VPN addresses of the PC.</summary>
    [Fact]
    [Trait("Threat", "ws-reach")]
    [Trait("Threat", "api-reach")]
    public async Task Port_ShouldNotListenOnNonLoopbackAddress_ByDefault()
    {
        var ct = TestContext.Current.CancellationToken;
        var address = NonLoopbackAddress();
        if (address == null)
        {
            Assert.Skip("This machine has no non-loopback IPv4 address.");
        }

        await using var host = await StartHostAsync(ct);
        using var client = new TcpClient();

        var error = await Assert.ThrowsAsync<SocketException>(async () => await client.ConnectAsync(address, Port, ct));

        Assert.Equal(SocketError.ConnectionRefused, error.SocketErrorCode);
    }

    /// <summary>
    /// When accepting debuggees on other machines, the endpoint listens on the given address (and loopback), not on every address of the PC:
    /// a device on the same LAN that is outside the closed network cannot reach it. Other loopback addresses (<c>127.0.0.2</c>, <c>127.0.0.3</c>) stand in
    /// for two addresses of the PC, so that it runs on a machine with one network.
    /// </summary>
    [Fact]
    [Trait("Threat", "ws-listen-address")]
    public async Task Port_ShouldListenOnlyOnGivenAddress_WhenAcceptingRemoteDebuggees()
    {
        var ct = TestContext.Current.CancellationToken;
        var given = IPAddress.Parse("127.0.0.2");
        var notGiven = IPAddress.Parse("127.0.0.3");
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = Port, RemoteDebuggeeListenAddresses = [given] });
        await host.StartAsync(ct);

        using var accepted = new TcpClient();
        await accepted.ConnectAsync(given, Port, ct);
        using var loopback = new TcpClient();
        await loopback.ConnectAsync(IPAddress.Loopback, Port, ct);
        using var refused = new TcpClient();
        var error = await Assert.ThrowsAsync<SocketException>(async () => await refused.ConnectAsync(notGiven, Port, ct));

        Assert.Equal(SocketError.ConnectionRefused, error.SocketErrorCode);
    }

    /// <summary>The unspecified addresses are rejected by the host itself, not only by the command line (they would listen on all interfaces).</summary>
    [Theory]
    [Trait("Threat", "ws-listen-address")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void Host_ShouldRejectUnspecifiedAddress_ForRemoteDebuggees(string address)
    {
        Assert.Throws<ArgumentException>(() => new DebuggerHost(new DebuggerHostOptions { Port = Port, RemoteDebuggeeListenAddresses = [IPAddress.Parse(address)] }));
    }

    /// <summary>
    /// An address that is not an address of this PC fails the start with "address not available" (the debugger's host turns it into guidance), and leaves no token file:
    /// the debugger does not come up without the address it was asked to listen on.
    /// </summary>
    [Fact]
    public async Task Start_ShouldFailWithAddressNotAvailable_WhenGivenAddressIsNotOfThisPc()
    {
        var ct = TestContext.Current.CancellationToken;
        // TEST-NET-1 (RFC 5737): never assigned to a real interface.
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = Port, RemoteDebuggeeListenAddresses = [IPAddress.Parse("192.0.2.1")] });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(ct));

        Assert.Contains(InnerChain(error), e => e is SocketException { SocketErrorCode: SocketError.AddressNotAvailable });
        Assert.False(File.Exists(AccessTokenFile.PathOf(Port)));
    }

    private static IEnumerable<Exception> InnerChain(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            yield return current;
        }
    }

    private static async Task<DebuggerHost> StartHostAsync(CancellationToken ct)
    {
        var host = new DebuggerHost(new DebuggerHostOptions { Port = Port });
        await host.StartAsync(ct);
        return host;
    }

    private static void AssertUnauthorized(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("token", string.Join(",", response.Headers.GetValues(LocalOrigin.RejectedHeader)));
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
    }

    private static ClientWebSocket CreateSocket(string? origin)
    {
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        if (origin != null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        return socket;
    }

    private static string? RejectedReason(ClientWebSocket socket)
        => socket.HttpResponseHeaders?
            .FirstOrDefault(header => string.Equals(header.Key, LocalOrigin.RejectedHeader, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault();

    private static IPAddress? NonLoopbackAddress()
        => NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address));
}

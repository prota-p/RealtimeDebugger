using System.Net;
using Microsoft.AspNetCore.Http;
using RealtimeDebugger.Observation.Infrastructure.Messaging;

namespace RealtimeDebugger.Tests.Unit.Observation.Messaging;

/// <summary>
/// Checks of the Observation Port: the Control API allows only requests from the same PC (the remote address is loopback, the Host is of the localhost family) that carry the Access Token of this launch
/// in <c>Authorization: Bearer</c>, and rejects every request with a browser's Origin.
/// </summary>
/// <remarks>
/// `/ws` with an Origin is
/// allowed only when it is of the localhost family (a native debuggee without an Origin is allowed). `/ws` does not check the token. The check that rejected is returned as a reason mark.
/// </remarks>
public sealed class ObservationPortAccessPolicyTests
{
    // A value made for the tests (not the value of a real launch).
    private const string Token = "unit-test-access-token";
    private const string ValidAuthorization = "Bearer " + Token;

    [Theory]
    [InlineData("127.0.0.1", "localhost:5000")]
    [InlineData("::1", "127.0.0.1:5000")]
    [InlineData("::ffff:127.0.0.1", "[::1]:5000")]
    [InlineData("127.0.0.1", "LOCALHOST")]
    public async Task EnforceAsync_ShouldAllowControlApiFromLoopback(string remoteAddress, string host)
    {
        var (context, nextCalled) = await EnforceAsync("/api/runs", remoteAddress, host);

        Assert.True(nextCalled());
        Assert.False(context.Response.Headers.ContainsKey(ObservationPortAccessPolicy.RejectedHeader));
    }

    [Fact]
    [Trait("Threat", "api-reach")]
    public async Task EnforceAsync_ShouldReturnForbidden_ForControlApiFromNonLoopback()
    {
        var (context, nextCalled) = await EnforceAsync("/api/inspect", "192.0.2.1", "localhost:5000");

        AssertRejected(context, nextCalled, "loopback");
    }

    /// <summary>Even if the remote address is loopback, a Host that is another name (DNS rebinding) or empty is not allowed.</summary>
    [Theory]
    [Trait("Threat", "api-reach")]
    [InlineData("evil.example:5000")]
    [InlineData("mypc.tailnet.ts.net")]
    [InlineData("0.0.0.0:5000")]
    [InlineData("")]
    public async Task EnforceAsync_ShouldReturnForbidden_WhenHostIsNotLocal(string host)
    {
        var (context, nextCalled) = await EnforceAsync("/api/runs", "127.0.0.1", host);

        AssertRejected(context, nextCalled, "host");
    }

    /// <summary>A request from a page of another site is rejected even when addressed to localhost on the same PC (all requests, not only writes).</summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [InlineData("/api/runs", "http://evil.example")]
    [InlineData("/api/shutdown", "http://evil.example")]
    [InlineData("/api/config/observation", "null")]
    [InlineData("/api/runs", "http://localhost.evil.example")]
    [InlineData("/api/runs", "file://")]
    public async Task EnforceAsync_ShouldReturnForbidden_ForControlApiFromOtherOrigin(string path, string origin)
    {
        var (context, nextCalled) = await EnforceAsync(path, "127.0.0.1", "localhost:5000", origin);

        AssertRejected(context, nextCalled, "origin");
    }

    /// <summary>
    /// There is no usage that calls the Control API from a browser page (tools and AI do not add an Origin). Even from a localhost page (an app under development,
    /// a Blazor WebAssembly debuggee, the UI itself), a request with an Origin is rejected. The same holds even if it has the correct token.
    /// </summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [InlineData("http://localhost:5173")]
    [InlineData("http://localhost:5000")]
    [InlineData("http://127.0.0.1:5100")]
    [InlineData("https://[::1]")]
    public async Task EnforceAsync_ShouldReturnForbidden_ForControlApiFromLocalPage(string origin)
    {
        var (context, nextCalled) = await EnforceAsync("/api/runs", "127.0.0.1", "localhost:5000", origin);

        AssertRejected(context, nextCalled, "origin");
    }

    /// <summary>Positive control: the entrance for debuggees allows a page on another port of localhost (a Blazor WebAssembly debuggee).</summary>
    [Theory]
    [InlineData("/ws", "http://localhost:5173")]
    [InlineData("/ws", "https://127.0.0.1")]
    [InlineData("/ws", "http://[::1]:8080")]
    public async Task EnforceAsync_ShouldAllow_WhenOriginIsLocal(string path, string origin)
    {
        var (_, nextCalled) = await EnforceAsync(path, "127.0.0.1", "localhost:5000", origin);

        Assert.True(nextCalled());
    }

    /// <summary>Native debuggees and Unity add neither an Origin nor a token. When debuggees on another PC are accepted, they come with this PC's own Host.</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(false, "localhost:5000")]
    [InlineData(true, "mypc.local:5000")]
    public async Task EnforceAsync_ShouldAllowWebSocketWithoutOriginOrToken(bool acceptRemote, string host)
    {
        var (_, nextCalled) = await EnforceAsync("/ws", "127.0.0.1", host, acceptRemote: acceptRemote, authorization: null);

        Assert.True(nextCalled());
    }

    [Theory]
    [Trait("Threat", "ws-cross-site")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnforceAsync_ShouldReturnForbidden_ForWebSocketFromOtherOrigin(bool acceptRemote)
    {
        var (context, nextCalled) = await EnforceAsync("/ws", "127.0.0.1", "localhost:5000", "http://evil.example", acceptRemote);

        AssertRejected(context, nextCalled, "origin");
    }

    /// <summary>DNS rebinding, which makes another name point to localhost. When debuggees on another PC are not accepted, `/ws` also checks the Host.</summary>
    [Fact]
    [Trait("Threat", "ws-cross-site")]
    public async Task EnforceAsync_ShouldReturnForbidden_ForWebSocketWithOtherHost()
    {
        var (context, nextCalled) = await EnforceAsync("/ws", "127.0.0.1", "evil.example:5000");

        AssertRejected(context, nextCalled, "host");
    }

    /// <summary>A request with two Origins is rejected without deciding which one to trust.</summary>
    [Fact]
    public async Task EnforceAsync_ShouldReturnForbidden_WhenOriginIsRepeated()
    {
        var context = CreateContext("/ws", "127.0.0.1", "localhost:5000");
        context.Request.Headers.Origin = new(["http://localhost", "http://evil.example"]);

        Assert.Equal("origin", ObservationPortAccessPolicy.Rejection(context, acceptRemoteDebuggees: false, Token));
    }

    /// <summary>The write entrances do not accept bodies that a page of another site can send without a preflight (none, text/plain, form).</summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [InlineData("POST", null)]
    [InlineData("POST", "text/plain")]
    [InlineData("PUT", "application/x-www-form-urlencoded")]
    [InlineData("PATCH", "multipart/form-data; boundary=x")]
    public async Task EnforceAsync_ShouldReturnUnsupportedMediaType_WhenWritingWithoutJson(string method, string? contentType)
    {
        var context = CreateContext("/api/shutdown", "127.0.0.1", "localhost:5000");
        context.Request.Method = method;
        context.Request.ContentType = contentType;

        var nextCalled = await EnforceAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, context.Response.StatusCode);
        Assert.Equal("content-type", context.Response.Headers[ObservationPortAccessPolicy.RejectedHeader].ToString());
    }

    [Theory]
    [InlineData("POST", "application/json")]
    [InlineData("PUT", "application/json; charset=utf-8")]
    [InlineData("GET", null)]
    [InlineData("DELETE", null)]
    public async Task EnforceAsync_ShouldAllow_WhenWritingWithJsonOrNotWriting(string method, string? contentType)
    {
        var context = CreateContext("/api/config/observation", "127.0.0.1", "localhost:5000");
        context.Request.Method = method;
        context.Request.ContentType = contentType;

        Assert.True(await EnforceAsync(context));
    }

    /// <summary>
    /// The Control API allows only requests that carry the value of this launch exactly once in <c>Authorization: Bearer</c>. No value, a different value, another scheme,
    /// no scheme, and extra spaces give 401 with the reason mark <c>token</c> and <c>WWW-Authenticate: Bearer</c>.
    /// </summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(null)]
    [InlineData("Bearer not-the-access-token")]
    [InlineData("Bearer ")]
    [InlineData("Basic " + Token)]
    [InlineData(Token)]
    [InlineData("Bearer " + Token + " ")]
    [InlineData("Bearer  " + Token)]
    [InlineData("Bearer " + Token + "x")]
    public async Task EnforceAsync_ShouldReturnUnauthorized_WhenControlApiLacksToken(string? authorization)
    {
        var (context, nextCalled) = await EnforceAsync("/api/runs", "127.0.0.1", "localhost:5000", authorization: authorization);

        AssertUnauthorized(context, nextCalled);
    }

    /// <summary>A request with two Authorization headers is rejected without deciding which one to trust, even if it contains the correct value.</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task EnforceAsync_ShouldReturnUnauthorized_WhenAuthorizationIsRepeated()
    {
        var context = CreateContext("/api/runs", "127.0.0.1", "localhost:5000", authorization: null);
        context.Request.Headers.Authorization = new([ValidAuthorization, ValidAuthorization]);

        var nextCalled = await EnforceAsync(context);

        AssertUnauthorized(context, () => nextCalled);
    }

    /// <summary>URLs remain in logs and history, so the Control API does not accept the value in the query.</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task EnforceAsync_ShouldReturnUnauthorized_WhenTokenIsOnlyInQuery()
    {
        var context = CreateContext("/api/runs", "127.0.0.1", "localhost:5000", authorization: null);
        context.Request.QueryString = new QueryString("?token=" + Token);

        var nextCalled = await EnforceAsync(context);

        AssertUnauthorized(context, () => nextCalled);
    }

    /// <summary>The token check comes after Origin, Host, and the remote address: a request from a page of another site is rejected with <c>origin</c> even without the value (the reason mark points to the earlier check).</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData("127.0.0.1", "localhost:5000", "http://evil.example", "origin")]
    [InlineData("127.0.0.1", "evil.example:5000", null, "host")]
    [InlineData("192.0.2.1", "localhost:5000", null, "loopback")]
    public async Task EnforceAsync_ShouldReportEarlierCheck_BeforeToken(string remoteAddress, string host, string? origin, string reason)
    {
        var (context, nextCalled) = await EnforceAsync("/api/runs", remoteAddress, host, origin, authorization: null);

        AssertRejected(context, nextCalled, reason);
    }

    /// <summary>The check of the body form comes after the token: a <c>text/plain</c> write without the value gives 401, not 415.</summary>
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task EnforceAsync_ShouldCheckTokenBeforeBodyShape()
    {
        var context = CreateContext("/api/shutdown", "127.0.0.1", "localhost:5000", authorization: null);
        context.Request.Method = "POST";
        context.Request.ContentType = "text/plain";

        var nextCalled = await EnforceAsync(context);

        AssertUnauthorized(context, () => nextCalled);
    }

    private static async Task<bool> EnforceAsync(DefaultHttpContext context)
    {
        var nextCalled = false;
        await ObservationPortAccessPolicy.EnforceAsync(context, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, acceptRemoteDebuggees: false, Token);
        return nextCalled;
    }

    private static void AssertRejected(DefaultHttpContext context, Func<bool> nextCalled, string reason)
    {
        Assert.False(nextCalled());
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal(reason, context.Response.Headers[ObservationPortAccessPolicy.RejectedHeader].ToString());
    }

    private static void AssertUnauthorized(DefaultHttpContext context, Func<bool> nextCalled)
    {
        Assert.False(nextCalled());
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal("token", context.Response.Headers[ObservationPortAccessPolicy.RejectedHeader].ToString());
        Assert.Equal("Bearer", context.Response.Headers.WWWAuthenticate.ToString());
    }

    private static async Task<(DefaultHttpContext Context, Func<bool> NextCalled)> EnforceAsync(
        string path, string remoteAddress, string host, string? origin = null, bool acceptRemote = false, string? authorization = ValidAuthorization)
    {
        var context = CreateContext(path, remoteAddress, host, authorization);
        if (origin != null)
        {
            context.Request.Headers.Origin = origin;
        }

        var nextCalled = false;
        await ObservationPortAccessPolicy.EnforceAsync(context, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, acceptRemote, Token);
        return (context, () => nextCalled);
    }

    /// <summary>By default adds a Bearer with the correct value (so that the positive controls of tests for checks other than the token are not rejected by the token).</summary>
    private static DefaultHttpContext CreateContext(string path, string remoteAddress, string host, string? authorization = ValidAuthorization)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Host = new HostString(host);
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
        if (authorization != null)
        {
            context.Request.Headers.Authorization = authorization;
        }

        return context;
    }
}

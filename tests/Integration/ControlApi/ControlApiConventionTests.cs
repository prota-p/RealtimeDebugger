using System.Net;
using System.Text;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>
/// Conventions applied to every endpoint of the Control API. The endpoints are enumerated from what <see cref="ControlApiEndpointHandler"/> registered, so an added endpoint
/// is covered automatically. Starts 1 host on a real port and sends requests to each endpoint.
/// </summary>
/// <remarks>
/// Conventions checked: reject requests without the Access Token, reject the Origin of other sites and an outside Host (the gate does not change with the spelling of the path), writing endpoints accept only a JSON body
/// (reject no body, <c>text/plain</c> and form, which a page of another site can send without a preflight), add no CORS headers.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class ControlApiConventionTests(ControlApiConventionTests.HostFixture fixture)
    : IClassFixture<ControlApiConventionTests.HostFixture>
{
    private const int Port = TestPorts.ControlApiConventions;

    public static TheoryData<string, string> Endpoints()
    {
        var data = new TheoryData<string, string>();
        foreach (var (method, path) in EnumerateEndpoints())
        {
            data.Add(method, path);
        }

        return data;
    }

    public static TheoryData<string, string> WritingEndpoints()
    {
        var data = new TheoryData<string, string>();
        foreach (var (method, path) in EnumerateEndpoints().Where(e => e.Method is "POST" or "PUT"))
        {
            data.Add(method, path);
        }

        return data;
    }

    [Fact]
    public void Endpoints_ShouldBeEnumerated()
    {
        // If the enumeration becomes empty, all the conventions below pass green without checking anything.
        Assert.Contains(EnumerateEndpoints(), e => e is { Method: "POST", Path: "/api/shutdown" });
        Assert.Contains(EnumerateEndpoints(), e => e is { Method: "GET", Path: "/api/runs/x/projects/x/statements/1" });
    }

    /// <summary>A request without the Access Token of this launch gets 401 and the reason mark <c>token</c> at every endpoint (no shutdown happens either).</summary>
    [Theory]
    [Trait("Threat", "port-token")]
    [MemberData(nameof(Endpoints))]
    public async Task Endpoint_ShouldRejectRequestWithoutToken(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        var response = await fixture.Anonymous.SendAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(response, "token", HttpStatusCode.Unauthorized);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(0, fixture.ShutdownRequests);
    }

    [Theory]
    [Trait("Threat", "api-cross-site")]
    [MemberData(nameof(Endpoints))]
    public async Task Endpoint_ShouldRejectRequestsWithOrigin(string method, string path)
    {
        // A page of another site, and a page on another port of localhost. There is no use of the Control API that calls it from a browser page.
        foreach (var origin in new[] { "http://evil.example", "http://localhost:5173" })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add("Origin", origin);

            var response = await fixture.Http.SendAsync(request, TestContext.Current.CancellationToken);

            AssertRejected(response, "origin");
        }
    }

    /// <summary>
    /// An outside Host (DNS rebinding, <c>0.0.0.0</c> which means all addresses) is rejected even when the path is rewritten with upper case, encoding or a trailing <c>/</c>.
    /// Checks that a leading <c>//</c>, which does not go through the gate, does not reach an endpoint either (404).
    /// </summary>
    [Theory]
    [Trait("Threat", "api-reach")]
    [MemberData(nameof(Endpoints))]
    public async Task Endpoint_ShouldRejectOtherHost_WhateverThePathSpelling(string method, string path)
    {
        var rest = path[4..];
        string[] spellings = [path, "/API" + rest, "/%61pi" + rest, path + "/"];
        foreach (var host in new[] { $"evil.example:{Port}", $"0.0.0.0:{Port}" })
        {
            foreach (var spelling in spellings)
            {
                var response = await SendWithHostAsync(method, spelling, host);

                AssertRejected(response, "host");
            }

            var doubled = await SendWithHostAsync(method, "/" + path, host);
            Assert.True(
                doubled.StatusCode == HttpStatusCode.NotFound || IsRejectedFor(doubled, "host"),
                $"{method} /{path} with Host {host} returned {(int)doubled.StatusCode}.");
        }
    }

    private async Task<HttpResponseMessage> SendWithHostAsync(string method, string path, string host)
    {
        // A relative "//api/..." is read as a URL with only the scheme omitted, so send an absolute URL.
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri($"http://localhost:{Port}{path}"));
        request.Headers.Host = host;
        return await fixture.Http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static bool IsRejectedFor(HttpResponseMessage response, string reason)
        => response.StatusCode == HttpStatusCode.Forbidden
           && response.Headers.TryGetValues(LocalOrigin.RejectedHeader, out var values)
           && values.SequenceEqual([reason]);

    /// <summary>
    /// Bodies that a page of another site can send without a preflight (none, <c>text/plain</c>, form) are rejected by the body format check in front of the endpoint
    /// (the reason mark is checked too, so that a 400 from the input validation inside the endpoint does not turn this green).
    /// </summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [MemberData(nameof(WritingEndpoints))]
    public async Task WritingEndpoint_ShouldRejectBodiesThatOtherSitesCanSend(string method, string path)
    {
        HttpContent?[] bodies =
        [
            null,
            new StringContent("{}", Encoding.UTF8, "text/plain"),
            new FormUrlEncodedContent([new KeyValuePair<string, string>("a", "b")]),
            new StringContent("{}", Encoding.UTF8, "multipart/form-data"),
        ];
        foreach (var body in bodies)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = body };

            var response = await fixture.Http.SendAsync(request, TestContext.Current.CancellationToken);

            AssertRejected(response, "content-type", HttpStatusCode.UnsupportedMediaType);
        }

        Assert.Equal(0, fixture.ShutdownRequests);
    }

    /// <summary>Positive control: a JSON body passes the check and reaches the endpoint (the JSON is unreadable, so the endpoint returns 400 and nothing happens).</summary>
    [Theory]
    [MemberData(nameof(WritingEndpoints))]
    public async Task WritingEndpoint_ShouldReachHandler_WhenBodyIsJson(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("not json", Encoding.UTF8, "application/json"),
        };

        var response = await fixture.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(response.Headers.Contains(LocalOrigin.RejectedHeader));
        Assert.Equal(0, fixture.ShutdownRequests);
    }

    /// <summary>
    /// A body that is not UTF-8 (the form in which curl in a Windows shell sends a Japanese note as Shift_JIS) gets 400, and the reason names UTF-8
    /// (if it said only that the format is wrong, the sender would keep suspecting the JSON format). Inspect returns 400 without a reason for a body error,
    /// and shutdown does not read the strings of the body (it checks only the <c>{}</c> form), so both are excluded.
    /// </summary>
    [Theory]
    [MemberData(nameof(WritingEndpoints))]
    public async Task WritingEndpoint_ShouldNameUtf8_WhenBodyIsNotUtf8(string method, string path)
    {
        if (path is "/api/inspect" or "/api/shutdown")
        {
            return;
        }

        // The JSON {"note": <a Japanese word>} in Shift_JIS bytes.
        byte[] body = [.. "{\"note\":\""u8, 0x83, 0x81, 0x83, 0x82, .. "\"}"u8];
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = content };

        var response = await fixture.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("UTF-8", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(0, fixture.ShutdownRequests);
    }

    /// <summary>
    /// An endpoint that does not exist (one from an old procedure, a typo) gets, with the token, 404 and a body that says where the current endpoints are (<c>.rtd/SKILL.md</c>).
    /// The gate works the same as for endpoints (401 without the token, an outside Host is rejected).
    /// </summary>
    [Theory]
    [Trait("Threat", "api-reach")]
    [InlineData("GET", "/api/config/observation/rows")]
    [InlineData("PUT", "/api/config/observation/rows/x/1")]
    public async Task UnknownEndpoint_ShouldPointAtTheReadme_BehindTheSameGate(string method, string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "PUT")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        var response = await fixture.Http.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains($"{method} {path}", body, StringComparison.Ordinal);
        Assert.Contains(".rtd/SKILL.md", body, StringComparison.Ordinal);

        using var withoutToken = new HttpRequestMessage(new HttpMethod(method), path);
        AssertRejected(await fixture.Anonymous.SendAsync(withoutToken, ct), "token", HttpStatusCode.Unauthorized);
        AssertRejected(await SendWithHostAsync(method, path, $"evil.example:{Port}"), "host");
    }

    /// <summary>CORS headers, which let a browser read the response, are not added even for a page on the same PC (nor for a preflight).</summary>
    [Theory]
    [Trait("Threat", "api-cross-site")]
    [MemberData(nameof(Endpoints))]
    public async Task Endpoint_ShouldNotSendCorsHeaders(string method, string path)
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var requestMethod in new[] { method, "OPTIONS" })
        {
            using var request = new HttpRequestMessage(new HttpMethod(requestMethod), path);
            request.Headers.Add("Origin", "http://localhost:5173");
            request.Headers.Add("Access-Control-Request-Method", method);

            var response = await fixture.Http.SendAsync(request, ct);

            Assert.DoesNotContain(response.Headers, header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void AssertRejected(HttpResponseMessage response, string reason, HttpStatusCode status = HttpStatusCode.Forbidden)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(reason, string.Join(",", response.Headers.GetValues(LocalOrigin.RejectedHeader)));
    }

    /// <summary>The endpoints of the Control API (the method, and the path with its parameters filled in). <c>ControlApiE2ETests</c> checks with a real run that GET has no side effects.</summary>
    private static IReadOnlyList<(string Method, string Path)> EnumerateEndpoints()
        => [.. ControlApiEndpointCatalog.Enumerate()
            .Select(e => (e.Method, ControlApiEndpointCatalog.Fill(e.Pattern, Argument)))];

    // The arguments are values readable as a number or as a name (statementId accepts only numbers). They need not exist, because what is checked is the rejection in front of the endpoint.
    private static string Argument(string name) => name == "statementId" ? "1" : "x";

    /// <summary>One host for the class (holds no observation state; counts shutdown requests when they come).</summary>
    public sealed class HostFixture : IAsyncLifetime
    {
        private readonly DebuggerHost _host = new(new DebuggerHostOptions { Port = Port });
        private int _shutdownRequests;

        /// <summary>
        /// Attaches the Access Token of this launch as Bearer (the conventions other than the token check that even a request with the correct value is rejected; the positive control reaches the endpoint).
        /// </summary>
        public HttpClient Http { get; } = new() { BaseAddress = new Uri($"http://localhost:{Port}") };

        /// <summary>A peer without the Access Token.</summary>
        public HttpClient Anonymous { get; } = new() { BaseAddress = new Uri($"http://localhost:{Port}") };

        public int ShutdownRequests => Volatile.Read(ref _shutdownRequests);

        public async ValueTask InitializeAsync()
        {
            _host.ShutdownRequested += () => Interlocked.Increment(ref _shutdownRequests);
            await _host.StartAsync(TestContext.Current.CancellationToken);
            Http.DefaultRequestHeaders.Authorization =
                (await AccessTokenFile.WaitAsync(Port, TestContext.Current.CancellationToken)).AuthorizationHeader;
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            Anonymous.Dispose();
            await _host.DisposeAsync();
        }
    }
}

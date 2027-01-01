using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Primitives;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Origin check of the browser and Access Token check for the UI endpoint, and the Content-Security-Policy of responses.</summary>
/// <remarks>
/// <para>
/// Host filtering of ASP.NET Core checks Host (<see cref="DebuggerApp"/>). This checks Origin: browsers always add Origin to POST and WebSocket,
/// so a request with Origin passes only from our own page (localhost, UI port) or <c>--allowed-origin</c> (the page as a relay serves it; scheme, name and port). This rejects
/// pages of other sites and of other ports of the same name (an app in development, a Blazor WebAssembly debuggee; the browser adds the cookie below to their requests too) from joining
/// the circuit (<c>/_blazor</c>) and writing log lines to client-log. Our own page sends its own Origin, so it passes. Requests without Origin (page load, static assets) pass.
/// </para>
/// <para>
/// A mistyped <c>--allowed-origin</c> leaves a page that opens but cannot connect, with nothing on the screen to say why. So a rejected Origin whose name is an allowed one
/// is written to the log, once per value and for a few values only (a page on another port must not be able to fill the log).
/// </para>
/// <para>
/// Next is the Access Token of this startup (<see cref="AccessToken"/>). The browser gets it in <c>?token=</c> of the URL
/// the debugger opens. A match moves it to a cookie and redirects to the URL without it (the value does not stay in the URL). After that all requests
/// (pages, static assets, circuit, client-log) need the cookie. It is HttpOnly (hidden from scripts), <c>SameSite=Strict</c>
/// (not sent from other sites) and named with the port (cookies are not separated by port, so it is not mixed up with a debugger on another port).
/// </para>
/// <para>
/// The CSP allows only bundled scripts, and no framing by other sites. <c>style-src</c> needs <c>'unsafe-inline'</c> for
/// Blazor <c>style</c> attributes, <c>img-src</c> needs <c>data:</c> for captured images (data URI).<c>connect-src 'self'</c> covers the circuit WebSocket.
/// </para>
/// </remarks>
internal sealed class UiPortAccessPolicy(IReadOnlyCollection<string> allowedOrigins, DebuggerAppOptions options, string accessToken, ILogger<UiPortAccessPolicy> logger)
{
    private const int MaxReportedOrigins = 8;

    private readonly ConcurrentDictionary<string, bool> _reportedOrigins = new(StringComparer.Ordinal);

    /// <summary>Response header showing the check that rejected (same name as the observation endpoint. The value is <c>origin</c>, <c>fetch-site</c>, <c>token</c> or <c>content-type</c>).</summary>
    public const string RejectedHeader = LocalOrigin.RejectedHeader;

    /// <summary>Name of the query with which the browser passes the Access Token.</summary>
    public const string TokenQueryName = "token";

    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
        + "connect-src 'self'; frame-ancestors 'self'; base-uri 'self'; form-action 'self'; object-src 'none'";

    private readonly string _cookieName = CookieName(options.UiPort);

    /// <summary>Name of the cookie that holds the Access Token.</summary>
    public static string CookieName(int uiPort) => $"rtd-token-{uiPort}";

    /// <summary>URL to open the UI (with the Access Token). Only passed to the browser, and never written to the log or the screen.</summary>
    public static string UrlWithToken(string uiUrl, string accessToken)
        => uiUrl + QueryString.Create(TokenQueryName, accessToken);

    public Task EnforceAsync(HttpContext context, RequestDelegate next)
    {
        var origin = context.Request.Headers.Origin;
        if (origin.Count > 1 || origin.Count == 1 && !LocalOrigin.IsOwnPage(origin[0]!, options.UiPort, allowedOrigins))
        {
            ReportNearMiss(origin);
            Reject(context, StatusCodes.Status403Forbidden, "origin");
            return Task.CompletedTask;
        }

        if (IsLoadedByAnotherPage(context.Request.Headers))
        {
            Reject(context, StatusCodes.Status403Forbidden, "fetch-site");
            return Task.CompletedTask;
        }

        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        if (context.Request.Query.TryGetValue(TokenQueryName, out var presented))
        {
            return presented.Count == 1 && AccessToken.Matches(accessToken, presented[0])
                ? MoveTokenToCookie(context)
                : RejectTokenAsync(context);
        }

        return AccessToken.Matches(accessToken, context.Request.Cookies[_cookieName])
            ? next(context)
            : RejectTokenAsync(context);
    }

    private void ReportNearMiss(StringValues origin)
    {
        if (origin.Count != 1 || !LocalOrigin.TryNormalize(origin[0]!, out var rejected))
        {
            return;
        }

        var name = new Uri(rejected).Host;
        if (allowedOrigins.Any(allowed => string.Equals(new Uri(allowed).Host, name, StringComparison.OrdinalIgnoreCase))
            && _reportedOrigins.Count < MaxReportedOrigins
            && _reportedOrigins.TryAdd(rejected, true))
        {
            logger.LogWarning(
                "Rejected a UI request from {Origin}: its name is allowed, but its scheme or port is not ({Allowed}). If this is the address you open the UI at, restart the debugger with --allowed-origin {Origin}. If it is another page of the same name, it is rejected as intended.",
                rejected,
                string.Join(", ", allowedOrigins),
                rejected);
        }
    }

    // A GET by `<script src>` or `<img>` has no Origin. Opening the page by a link stays allowed; no header means no current browser.
    private static bool IsLoadedByAnotherPage(IHeaderDictionary headers)
    {
        var site = headers["Sec-Fetch-Site"];
        if (site.Count == 0 || site.Count == 1 && site[0] is "same-origin" or "none")
        {
            return false;
        }

        return !(headers["Sec-Fetch-Mode"] == "navigate" && headers["Sec-Fetch-Dest"] == "document");
    }

    /// <summary>Rejects a request and shows the check that rejected it in <see cref="RejectedHeader"/>.</summary>
    public static void Reject(HttpContext context, int statusCode, string reason)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers[RejectedHeader] = reason;
    }

    private Task MoveTokenToCookie(HttpContext context)
    {
        // Secure is not set (localhost is http. Even behind a relay it is http as seen from the debugger). No expiry is set (the value changes on every startup).
        context.Response.Cookies.Append(
            _cookieName,
            accessToken,
            new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
        context.Response.Headers.CacheControl = "no-store";

        var query = new QueryBuilder();
        foreach (var (name, values) in context.Request.Query)
        {
            if (!string.Equals(name, TokenQueryName, StringComparison.OrdinalIgnoreCase))
            {
                query.Add(name, values.Select(value => value ?? string.Empty));
            }
        }

        // The redirect target is only within this endpoint. A path starting with `//name/` is not used, because the browser reads it as another site.
        var path = context.Request.Path.Value is { } requested && !requested.StartsWith("//", StringComparison.Ordinal) && !requested.Contains('\\')
            ? context.Request.Path
            : new PathString("/");
        context.Response.Redirect(path.ToUriComponent() + query.ToQueryString().ToUriComponent());
        return Task.CompletedTask;
    }

    private Task RejectTokenAsync(HttpContext context)
    {
        Reject(context, StatusCodes.Status401Unauthorized, AccessToken.RejectedReason);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "text/plain; charset=utf-8";
        // Neither the value nor the absolute path of its location is written (this response is also returned to a peer that does not know the value).
        return context.Response.WriteAsync(
            "RealtimeDebugger: this page needs the access token of the running debugger.\n"
            + "The debugger opens the browser with it at startup and prints the URL to its terminal. After a restart,\n"
            + "or in another browser, open that URL, or\n"
            + $"  {DebuggerApp.UiUrlOf(options)}?{TokenQueryName}=<token>\n"
            + $"where <token> is the \"token\" value in {AccessToken.FileName(options.Port)}, in the RealtimeDebugger folder under\n"
            + "your local application data folder (see .rtd/SKILL.md).\n");
    }
}

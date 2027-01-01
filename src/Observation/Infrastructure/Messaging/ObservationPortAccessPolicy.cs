using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

/// <summary>Decides, in front of the observation port (<c>/ws</c> for debuggees and <c>/api</c> for the Control API), who may come in.</summary>
/// <remarks>
/// <para>
/// What is rejected and why is under the threat keys of threat-model.md (<c>ws-cross-site</c>, <c>api-cross-site</c>, <c>port-token</c>).
/// The Control API lets through only requests from the same PC (loopback source, localhost-type Host) that have no Origin and whose Access Token matches this launch.
/// <c>/ws</c> lets through requests whose Origin is localhost-type or absent, and skips the Host check only while accepting remote debuggees
/// (<c>RemoteDebuggeeListenAddresses</c> is set): a remote debuggee may connect by a name, and a browser page is rejected by Origin regardless of Host.
/// </para>
/// <para>
/// Writes to the Control API (POST, PUT, PATCH) accept only a JSON body. This does not rely on how each endpoint reads its body, but is applied here to all endpoints.
/// On rejection, returns 403 (401 for the token, 415 for the form of the body) and the check that rejected it in <see cref="RejectedHeader"/>.
/// </para>
/// </remarks>
internal static class ObservationPortAccessPolicy
{
    /// <summary>Response header that shows the check that rejected the request (the value is <c>loopback</c>, <c>host</c>, <c>origin</c>, <c>token</c>, or <c>content-type</c>).</summary>
    public const string RejectedHeader = LocalOrigin.RejectedHeader;

    private const string BearerPrefix = "Bearer ";

    public static async Task EnforceAsync(HttpContext context, RequestDelegate next, bool acceptRemoteDebuggees, string accessToken)
    {
        if (Rejection(context, acceptRemoteDebuggees, accessToken) is { } reason)
        {
            context.Response.StatusCode = reason switch
            {
                "content-type" => StatusCodes.Status415UnsupportedMediaType,
                AccessToken.RejectedReason => StatusCodes.Status401Unauthorized,
                _ => StatusCodes.Status403Forbidden,
            };
            context.Response.Headers[RejectedHeader] = reason;
            if (reason == AccessToken.RejectedReason)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
            }

            return;
        }

        await next(context).ConfigureAwait(false);
    }

    /// <summary>Reason for rejecting. null to let it through.</summary>
    internal static string? Rejection(HttpContext context, bool acceptRemoteDebuggees, string accessToken)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api"))
        {
            if (!IsLoopback(context.Connection.RemoteIpAddress)) return "loopback";
            if (!IsLocalHost(context.Request.Host)) return "host";
            if (context.Request.Headers.Origin.Count != 0) return "origin";
            if (!HasAccessToken(context.Request.Headers.Authorization, accessToken)) return AccessToken.RejectedReason;
            return IsWriting(context.Request.Method) && !context.Request.HasJsonContentType() ? "content-type" : null;
        }

        if (path.StartsWithSegments("/ws"))
        {
            if (!acceptRemoteDebuggees && !IsLocalHost(context.Request.Host)) return "host";
            return IsAllowedOrigin(context.Request.Headers.Origin) ? null : "origin";
        }

        return null;
    }

    private static bool IsWriting(string method)
        => HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method);

    /// <summary>Whether there is exactly one <c>Authorization: Bearer &lt;token&gt;</c> and its value matches. Not accepted in the query (URLs remain in logs and history).</summary>
    internal static bool HasAccessToken(StringValues authorization, string accessToken)
        => authorization.Count == 1
           && authorization[0] is { } header
           && header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
           && AccessToken.Matches(accessToken, header[BearerPrefix.Length..]);

    internal static bool IsLoopback(IPAddress? address)
        => address != null
           && (IPAddress.IsLoopback(address)
               || address.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(address.MapToIPv4()));

    /// <summary>Whether the Host header is localhost-type (does not check the port; false if absent).</summary>
    internal static bool IsLocalHost(HostString host)
        => host.HasValue && LocalOrigin.IsLocalHostName(host.Host);

    /// <summary>Origin of the debuggee endpoint: whether it is absent, or is exactly one and localhost-type. The observation port is not relayed, so the origins of <c>--allowed-origin</c> are not allowed.</summary>
    internal static bool IsAllowedOrigin(StringValues origin)
        => origin.Count == 0 || origin.Count == 1 && LocalOrigin.IsAllowed(origin[0]!, []);
}

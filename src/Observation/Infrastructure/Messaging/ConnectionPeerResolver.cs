using System.Net;
using Microsoft.AspNetCore.Http;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

/// <summary>Finds out, when a debuggee connection is accepted, which process on this PC holds its peer side.</summary>
internal static class ConnectionPeerResolver
{
    /// <summary>The peer of the connection of <paramref name="context"/>. Its process is unknown unless the connection comes from this PC and not from a browser page.</summary>
    /// <remarks>
    /// A connection with an Origin is made by a browser on behalf of a page. The process that holds it is the browser, not the debuggee,
    /// so a page could have the browser's own window captured by declaring the browser's id. A debuggee in a browser cannot read its process id anyway.
    /// </remarks>
    public static ConnectionPeer Resolve(HttpContext context, IConnectionPeerProcessQuery? query)
    {
        var connection = context.Connection;
        if (query is null
            || context.Request.Headers.Origin.Count != 0
            || connection.RemoteIpAddress is not { } remote
            || connection.LocalIpAddress is not { } local
            || !IPAddress.IsLoopback(remote))
        {
            return ConnectionPeer.Unknown();
        }

        return new ConnectionPeer(query.FindPeerProcessId(
            new IPEndPoint(Unmapped(remote), connection.RemotePort),
            new IPEndPoint(Unmapped(local), connection.LocalPort)));
    }

    // The OS keeps IPv4 and IPv6 connections in separate tables, so an IPv4 address written as IPv6 is asked as IPv4.
    private static IPAddress Unmapped(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

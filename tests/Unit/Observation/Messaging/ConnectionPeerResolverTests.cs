using System.Net;
using Microsoft.AspNetCore.Http;
using RealtimeDebugger.Observation.Infrastructure.Messaging;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Tests.Unit.Observation.Messaging;

/// <summary>
/// When a debuggee connection is accepted, the process holding its peer side is asked for only where the answer is the debuggee:
/// a connection from this PC that is not made by a browser page. For any other connection the process stays unknown, and no declared process id is confirmed.
/// </summary>
[Trait("Threat", "screenshot-target")]
public sealed class ConnectionPeerResolverTests
{
    private const int HolderProcessId = 4242;
    private const int PeerPort = 50123;
    private const int ListenPort = 5197;

    [Fact]
    public void Resolve_ShouldAskTheOsForTheHolder_WhenTheConnectionComesFromThisPc()
    {
        var query = new RecordingQuery();

        var peer = ConnectionPeerResolver.Resolve(Connection(IPAddress.Loopback, IPAddress.Loopback), query);

        Assert.Equal((new IPEndPoint(IPAddress.Loopback, PeerPort), new IPEndPoint(IPAddress.Loopback, ListenPort)), Assert.Single(query.Asked));
        Assert.Equal(HolderProcessId, peer.Confirm(HolderProcessId));
    }

    /// <summary>The OS keeps IPv4 connections in the IPv4 table even when the listener reports their addresses as IPv6.</summary>
    [Fact]
    public void Resolve_ShouldAskAsIPv4_WhenTheAddressIsIPv4WrittenAsIPv6()
    {
        var query = new RecordingQuery();

        ConnectionPeerResolver.Resolve(Connection(IPAddress.Loopback.MapToIPv6(), IPAddress.Loopback.MapToIPv6()), query);

        Assert.Equal((new IPEndPoint(IPAddress.Loopback, PeerPort), new IPEndPoint(IPAddress.Loopback, ListenPort)), Assert.Single(query.Asked));
    }

    /// <summary>A page in a browser connects with an Origin. The holder of that connection is the browser, so asking would confirm the browser's id and let a page have the browser's window captured.</summary>
    [Fact]
    public void Resolve_ShouldNotAsk_WhenTheConnectionHasAnOrigin()
    {
        var query = new RecordingQuery();
        var context = Connection(IPAddress.Loopback, IPAddress.Loopback);
        context.Request.Headers.Origin = "http://localhost:5000";

        var peer = ConnectionPeerResolver.Resolve(context, query);

        Assert.Empty(query.Asked);
        Assert.Null(peer.Confirm(HolderProcessId));
    }

    /// <summary>A process id of another machine says nothing about a process of this PC.</summary>
    [Fact]
    public void Resolve_ShouldNotAsk_WhenTheConnectionComesFromAnotherMachine()
    {
        var query = new RecordingQuery();

        var peer = ConnectionPeerResolver.Resolve(Connection(IPAddress.Parse("192.168.10.20"), IPAddress.Parse("192.168.10.5")), query);

        Assert.Empty(query.Asked);
        Assert.Null(peer.Confirm(HolderProcessId));
    }

    /// <summary>Where the OS cannot be asked (no port registered) or has no such connection, nothing is confirmed.</summary>
    [Fact]
    public void Resolve_ShouldConfirmNothing_WhenTheHolderIsNotKnown()
    {
        var context = Connection(IPAddress.Loopback, IPAddress.Loopback);

        Assert.Null(ConnectionPeerResolver.Resolve(context, query: null).Confirm(HolderProcessId));
        Assert.Null(ConnectionPeerResolver.Resolve(context, new RecordingQuery { Holder = null }).Confirm(HolderProcessId));
    }

    private static DefaultHttpContext Connection(IPAddress remote, IPAddress local)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote;
        context.Connection.RemotePort = PeerPort;
        context.Connection.LocalIpAddress = local;
        context.Connection.LocalPort = ListenPort;
        return context;
    }

    private sealed class RecordingQuery : IConnectionPeerProcessQuery
    {
        public int? Holder { get; init; } = HolderProcessId;

        public List<(IPEndPoint Peer, IPEndPoint Local)> Asked { get; } = [];

        public int? FindPeerProcessId(IPEndPoint peer, IPEndPoint local)
        {
            Asked.Add((peer, local));
            return Holder;
        }
    }
}

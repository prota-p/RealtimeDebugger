using System.Net;
using System.Net.Sockets;
using RealtimeDebugger.WindowsScreenCapture;

namespace RealtimeDebugger.Tests.Platforms.Windows.Unit;

/// <summary>
/// Asks the OS which process holds the peer side of a real connection inside this PC. The test process holds both ends, so the answer is its own id.
/// This is what decides whether a `process` target of a `Screenshot` may use the process id a debuggee declares.
/// </summary>
[Trait("Threat", "screenshot-target")]
public sealed class WindowsConnectionPeerProcessQueryTests
{
    public static TheoryData<string> LoopbackAddresses => ["127.0.0.1", "::1"];

    [Theory]
    [MemberData(nameof(LoopbackAddresses))]
    public async Task FindPeerProcessId_ShouldReturnTheProcessHoldingThePeerSide(string loopback)
    {
        var (client, accepted, listener) = await ConnectAsync(IPAddress.Parse(loopback));
        using (client)
        using (accepted)
        using (listener)
        {
            var holder = new WindowsConnectionPeerProcessQuery().FindPeerProcessId(
                (IPEndPoint)accepted.Client.RemoteEndPoint!, (IPEndPoint)accepted.Client.LocalEndPoint!);

            Assert.Equal(Environment.ProcessId, holder);
        }
    }

    /// <summary>A pair of endpoints that is not a connection of this PC has no holder (a wrong pair must not find the process of another connection that shares one port).</summary>
    [Theory]
    [MemberData(nameof(LoopbackAddresses))]
    public async Task FindPeerProcessId_ShouldReturnNull_WhenThereIsNoSuchConnection(string loopback)
    {
        var (client, accepted, listener) = await ConnectAsync(IPAddress.Parse(loopback));
        using (client)
        using (accepted)
        using (listener)
        {
            var peer = (IPEndPoint)accepted.Client.RemoteEndPoint!;
            var local = (IPEndPoint)accepted.Client.LocalEndPoint!;
            var query = new WindowsConnectionPeerProcessQuery();

            // The server's own side (the two ends swapped), and the peer's port paired with a port the connection does not go to.
            Assert.Null(query.FindPeerProcessId(peer, new IPEndPoint(local.Address, peer.Port)));
            Assert.Null(query.FindPeerProcessId(new IPEndPoint(peer.Address, local.Port), local));
        }
    }

    [Fact]
    public void FindPeerProcessId_ShouldReturnNull_WhenTheTwoEndsAreOfDifferentAddressFamilies()
    {
        var holder = new WindowsConnectionPeerProcessQuery().FindPeerProcessId(
            new IPEndPoint(IPAddress.Loopback, 50123), new IPEndPoint(IPAddress.IPv6Loopback, 5197));

        Assert.Null(holder);
    }

    private static async Task<(TcpClient Client, TcpClient Accepted, TcpListener Listener)> ConnectAsync(IPAddress loopback)
    {
        var ct = TestContext.Current.CancellationToken;
        var listener = new TcpListener(loopback, 0);
        listener.Start();
        var client = new TcpClient(loopback.AddressFamily);
        await client.ConnectAsync(loopback, ((IPEndPoint)listener.LocalEndpoint).Port, ct);
        var accepted = await listener.AcceptTcpClientAsync(ct);
        return (client, accepted, listener);
    }
}

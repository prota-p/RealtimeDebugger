using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.WindowsScreenCapture;

/// <summary>Reads the OS table of TCP connections with their owning processes. A connection inside this PC has one row per end; the row whose local port is the peer's port belongs to the peer.</summary>
internal sealed class WindowsConnectionPeerProcessQuery : IConnectionPeerProcessQuery
{
    // The table can grow between the call that asks for the size and the call that reads it.
    private const int MaxReadAttempts = 4;

    public int? FindPeerProcessId(IPEndPoint peer, IPEndPoint local)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(local);
        if (peer.AddressFamily != local.AddressFamily)
        {
            return null;
        }

        var layout = peer.AddressFamily switch
        {
            AddressFamily.InterNetwork => TcpRowLayout.IPv4,
            AddressFamily.InterNetworkV6 => TcpRowLayout.IPv6,
            _ => null,
        };
        return layout is null ? null : Find(layout, peer, local);
    }

    private static int? Find(TcpRowLayout layout, IPEndPoint peer, IPEndPoint local)
    {
        var size = 0;
        var result = NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, false, layout.AddressFamily, NativeMethods.TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
        for (var attempt = 0; attempt < MaxReadAttempts && result == NativeMethods.ERROR_INSUFFICIENT_BUFFER; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = NativeMethods.GetExtendedTcpTable(buffer, ref size, false, layout.AddressFamily, NativeMethods.TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
                if (result == 0)
                {
                    return FindInTable(buffer, layout, peer, local);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return null;
    }

    private static int? FindInTable(IntPtr table, TcpRowLayout layout, IPEndPoint peer, IPEndPoint local)
    {
        var peerAddress = peer.Address.GetAddressBytes();
        var localAddress = local.Address.GetAddressBytes();
        var address = new byte[layout.AddressLength];
        var rowCount = Marshal.ReadInt32(table);
        var row = table + sizeof(int);
        for (var i = 0; i < rowCount; i++, row += layout.RowSize)
        {
            if (PortAt(row + layout.LocalPortOffset) != peer.Port || PortAt(row + layout.RemotePortOffset) != local.Port)
            {
                continue;
            }

            Marshal.Copy(row + layout.LocalAddressOffset, address, 0, address.Length);
            if (!address.AsSpan().SequenceEqual(peerAddress))
            {
                continue;
            }

            Marshal.Copy(row + layout.RemoteAddressOffset, address, 0, address.Length);
            if (address.AsSpan().SequenceEqual(localAddress))
            {
                return Marshal.ReadInt32(row + layout.OwnerOffset);
            }
        }

        return null;
    }

    // A port is in network byte order in the low 16 bits of a 32-bit field.
    private static int PortAt(IntPtr field) => (Marshal.ReadByte(field) << 8) | Marshal.ReadByte(field + 1);

    /// <summary>Byte offsets in one row (<c>MIB_TCPROW_OWNER_PID</c> / <c>MIB_TCP6ROW_OWNER_PID</c>).</summary>
    private sealed record TcpRowLayout(int AddressFamily, int RowSize, int AddressLength, int LocalAddressOffset, int LocalPortOffset, int RemoteAddressOffset, int RemotePortOffset, int OwnerOffset)
    {
        public static readonly TcpRowLayout IPv4 = new(NativeMethods.AF_INET, 24, 4, 4, 8, 12, 16, 20);
        public static readonly TcpRowLayout IPv6 = new(NativeMethods.AF_INET6, 56, 16, 0, 20, 24, 44, 52);
    }
}

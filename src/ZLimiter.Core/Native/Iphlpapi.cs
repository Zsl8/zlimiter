using System.Net;
using System.Runtime.InteropServices;

namespace ZLimiter.Core.Native;

/// <summary>
/// Thin wrapper over iphlpapi's GetExtendedTcpTable / GetExtendedUdpTable.
/// These give us the owning PID for every TCP/UDP endpoint, which is how we map
/// a captured packet (by local port) back to a process. IPv4 + IPv6.
/// </summary>
public static class Iphlpapi
{
    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int NO_ERROR = 0;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private enum TCP_TABLE_CLASS { TCP_TABLE_OWNER_PID_ALL = 5 }
    private enum UDP_TABLE_CLASS { UDP_TABLE_OWNER_PID = 1 }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public uint localPort;   // network byte order, low 16 bits
        public uint remoteAddr;
        public uint remotePort;
        public uint owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] localAddr;
        public uint localScopeId;
        public uint localPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] remoteAddr;
        public uint remoteScopeId;
        public uint remotePort;
        public uint state;
        public uint owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDPROW_OWNER_PID
    {
        public uint localAddr;
        public uint localPort;
        public uint owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] localAddr;
        public uint localScopeId;
        public uint localPort;
        public uint owningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort,
        int ipVersion, TCP_TABLE_CLASS tableClass, int reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int dwOutBufLen, bool sort,
        int ipVersion, UDP_TABLE_CLASS tableClass, int reserved);

    /// <summary>One owner record: (local port, protocol) -&gt; PID. Ports are host-order.</summary>
    public readonly record struct PortOwner(ushort LocalPort, bool IsTcp, int Pid);

    /// <summary>
    /// Builds a fast lookup of localPort -&gt; PID across TCP4/TCP6/UDP4/UDP6.
    /// Multiple PIDs can technically share a UDP port; last writer wins, which is
    /// good enough for attribution since shared ports are rare for the apps we shape.
    /// </summary>
    public static Dictionary<ushort, int> BuildPortToPidMap()
    {
        var map = new Dictionary<ushort, int>(512);
        try
        {
            foreach (var o in QueryTcp(AF_INET)) map[o.LocalPort] = o.Pid;
            foreach (var o in QueryTcp(AF_INET6)) map[o.LocalPort] = o.Pid;
            foreach (var o in QueryUdp(AF_INET)) map[o.LocalPort] = o.Pid;
            foreach (var o in QueryUdp(AF_INET6)) map[o.LocalPort] = o.Pid;
        }
        catch
        {
            // If the connection tables can't be read we simply return what we have.
            // The shaper degrades gracefully (un-attributed packets pass through).
        }
        return map;
    }

    private static IEnumerable<PortOwner> QueryTcp(int af)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size == 0) yield break;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            uint ret = GetExtendedTcpTable(buffer, ref size, false, af, TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL, 0);
            if (ret != NO_ERROR) yield break;

            int count = Marshal.ReadInt32(buffer);
            IntPtr row = buffer + 4;

            if (af == AF_INET)
            {
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < count; i++)
                {
                    var r = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(row);
                    yield return new PortOwner(NetworkToHostPort(r.localPort), true, (int)r.owningPid);
                    row += rowSize;
                }
            }
            else
            {
                int rowSize = Marshal.SizeOf<MIB_TCP6ROW_OWNER_PID>();
                for (int i = 0; i < count; i++)
                {
                    var r = Marshal.PtrToStructure<MIB_TCP6ROW_OWNER_PID>(row);
                    yield return new PortOwner(NetworkToHostPort(r.localPort), true, (int)r.owningPid);
                    row += rowSize;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<PortOwner> QueryUdp(int af)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID, 0);
        if (size == 0) yield break;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            uint ret = GetExtendedUdpTable(buffer, ref size, false, af, UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID, 0);
            if (ret != NO_ERROR) yield break;

            int count = Marshal.ReadInt32(buffer);
            IntPtr row = buffer + 4;

            if (af == AF_INET)
            {
                int rowSize = Marshal.SizeOf<MIB_UDPROW_OWNER_PID>();
                for (int i = 0; i < count; i++)
                {
                    var r = Marshal.PtrToStructure<MIB_UDPROW_OWNER_PID>(row);
                    yield return new PortOwner(NetworkToHostPort(r.localPort), false, (int)r.owningPid);
                    row += rowSize;
                }
            }
            else
            {
                int rowSize = Marshal.SizeOf<MIB_UDP6ROW_OWNER_PID>();
                for (int i = 0; i < count; i++)
                {
                    var r = Marshal.PtrToStructure<MIB_UDP6ROW_OWNER_PID>(row);
                    yield return new PortOwner(NetworkToHostPort(r.localPort), false, (int)r.owningPid);
                    row += rowSize;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // The table stores the port in the low 16 bits, network byte order.
    private static ushort NetworkToHostPort(uint raw)
    {
        ushort net = (ushort)(raw & 0xFFFF);
        return (ushort)IPAddress.NetworkToHostOrder((short)net);
    }
}

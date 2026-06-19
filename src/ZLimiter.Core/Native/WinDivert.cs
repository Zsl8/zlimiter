using System.Runtime.InteropServices;

namespace ZLimiter.Core.Native;

/// <summary>
/// Managed P/Invoke bindings for WinDivert 2.2 (https://reqrypt.org/windivert.html).
/// WinDivert is a user-mode packet capture/inject library backed by a vendor-signed
/// WFP kernel driver, so it loads on stock x64 Windows 10/11 without test-signing.
///
/// We use it to pull a process's packets into user space and re-inject them on a
/// token-bucket schedule (real rate limiting). The WINDIVERT_ADDRESS is treated as
/// an opaque 80-byte blob: we decode only the flags we need and hand the exact same
/// blob back to WinDivertSend so re-injection is faithful.
/// </summary>
public static class WinDivert
{
    private const string Dll = "WinDivert.dll";

    /// <summary>Size of WINDIVERT_ADDRESS in WinDivert 2.x.</summary>
    public const int AddressSize = 80;

    /// <summary>Max single packet we will buffer (jumbo-safe).</summary>
    public const int MaxPacketSize = 65535;

    public enum Layer
    {
        Network = 0,
        NetworkForward = 1,
        Flow = 2,
        Socket = 3,
        Reflect = 4
    }

    [Flags]
    public enum OpenFlags : ulong
    {
        None = 0,
        Sniff = 0x0001,
        Drop = 0x0002,
        RecvOnly = 0x0004,
        SendOnly = 0x0008,
        NoInstall = 0x0010,
        Fragments = 0x0020
    }

    public enum Param
    {
        QueueLength = 0,
        QueueTime = 1,
        QueueSize = 2,
        VersionMajor = 3,
        VersionMinor = 4
    }

    public static readonly IntPtr InvalidHandle = new(-1);

    [DllImport(Dll, SetLastError = true, CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr WinDivertOpen(
        [MarshalAs(UnmanagedType.LPStr)] string filter, Layer layer, short priority, OpenFlags flags);

    [DllImport(Dll, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertRecv(
        IntPtr handle, byte[] pPacket, uint packetLen, out uint recvLen, byte[] pAddr);

    [DllImport(Dll, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertSend(
        IntPtr handle, byte[] pPacket, uint packetLen, out uint sendLen, byte[] pAddr);

    [DllImport(Dll, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertClose(IntPtr handle);

    [DllImport(Dll, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertSetParam(IntPtr handle, Param param, ulong value);

    [DllImport(Dll, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertGetParam(IntPtr handle, Param param, out ulong value);

    // --- WINDIVERT_ADDRESS field decoding -------------------------------------
    // Layout: [0..7] INT64 Timestamp, [8..11] packed flags, [12..15] Reserved2,
    //         [16..79] layer-specific union. We only read the packed-flags dword.
    private const int FlagsOffset = 8;

    private static uint ReadFlags(byte[] addr) => BitConverter.ToUInt32(addr, FlagsOffset);

    /// <summary>True if this is an outbound packet (relevant only at the NETWORK layer).</summary>
    public static bool IsOutbound(byte[] addr) => (ReadFlags(addr) & (1u << 17)) != 0;

    /// <summary>True if the packet is IPv6.</summary>
    public static bool IsIPv6(byte[] addr) => (ReadFlags(addr) & (1u << 20)) != 0;

    /// <summary>True if the packet is loopback (we never throttle loopback).</summary>
    public static bool IsLoopback(byte[] addr) => (ReadFlags(addr) & (1u << 18)) != 0;
}

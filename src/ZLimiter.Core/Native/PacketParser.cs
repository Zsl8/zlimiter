using System.Buffers.Binary;

namespace ZLimiter.Core.Native;

/// <summary>
/// Minimal, allocation-free IPv4/IPv6 + TCP/UDP header reader. We only need enough
/// to find the transport ports so we can attribute a packet to a local port (and
/// therefore a PID via <see cref="Iphlpapi"/>). We do not modify packet bytes.
/// </summary>
public static class PacketParser
{
    public readonly record struct PortInfo(bool Parsed, ushort SrcPort, ushort DstPort, bool IsTcp);

    private const byte ProtoTcp = 6;
    private const byte ProtoUdp = 17;

    /// <summary>
    /// Extracts transport ports from a raw IP packet. Returns Parsed=false for
    /// non-TCP/UDP packets (ICMP, etc.) which we always pass through un-throttled.
    /// </summary>
    /// <summary>
    /// Returns the REMOTE IP address bytes for a packet (4 bytes v4, 16 bytes v6) without
    /// allocating. Remote = destination for outbound, source for inbound. Empty span if the
    /// packet is too short. Used by filter enforcement to match remote IP/domain criteria.
    /// </summary>
    public static ReadOnlySpan<byte> RemoteIp(byte[] packet, int length, bool isIPv6, bool outbound)
    {
        if (isIPv6)
        {
            if (length < 40) return default;
            return packet.AsSpan(outbound ? 24 : 8, 16);  // v6 src@8, dst@24
        }
        if (length < 20) return default;
        return packet.AsSpan(outbound ? 16 : 12, 4);       // v4 src@12, dst@16
    }

    public static PortInfo TryGetPorts(byte[] packet, int length, bool isIPv6)
    {
        try
        {
            if (length < 1) return default;
            return isIPv6 ? ParseV6(packet, length) : ParseV4(packet, length);
        }
        catch
        {
            // Malformed/truncated packet: treat as "unknown" and let it pass.
            return default;
        }
    }

    private static PortInfo ParseV4(byte[] p, int length)
    {
        // IPv4: first byte high nibble = version (4), low nibble = IHL in 32-bit words.
        int ihl = (p[0] & 0x0F) * 4;
        if (ihl < 20 || length < ihl + 4) return default;

        byte protocol = p[9];
        if (protocol != ProtoTcp && protocol != ProtoUdp) return default;

        ushort src = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(ihl, 2));
        ushort dst = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(ihl + 2, 2));
        return new PortInfo(true, src, dst, protocol == ProtoTcp);
    }

    private static PortInfo ParseV6(byte[] p, int length)
    {
        // IPv6 fixed header is 40 bytes; NextHeader is at offset 6.
        if (length < 44) return default;

        byte next = p[6];
        int offset = 40;

        // Walk a small number of common extension headers to reach the transport header.
        // (Hop-by-Hop, Routing, Destination Options, Fragment use the 8-byte ext format.)
        int guard = 0;
        while (next is 0 or 43 or 60 or 44 && guard++ < 8)
        {
            if (length < offset + 8) return default;
            byte newNext = p[offset];
            int extLen = next == 44 ? 8 : (p[offset + 1] + 1) * 8; // fragment header is fixed 8 bytes
            offset += extLen;
            next = newNext;
        }

        if (next != ProtoTcp && next != ProtoUdp) return default;
        if (length < offset + 4) return default;

        ushort src = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(offset, 2));
        ushort dst = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(offset + 2, 2));
        return new PortInfo(true, src, dst, next == ProtoTcp);
    }
}

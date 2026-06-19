using System.Net;
using ZLimiter.Core.Models;

namespace ZLimiter.Core.Filtering;

/// <summary>A parsed IP match rule: single address, CIDR, or inclusive range. Family-aware.</summary>
public readonly struct IpRule
{
    public readonly byte[] Low;
    public readonly byte[] High;
    private IpRule(byte[] lo, byte[] hi) { Low = lo; High = hi; }

    public static bool TryParse(string text, out IpRule rule)
    {
        rule = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        try
        {
            if (text.Contains('/'))
            {
                var parts = text.Split('/', 2);
                if (!IPAddress.TryParse(parts[0].Trim(), out var ip)) return false;
                if (!int.TryParse(parts[1].Trim(), out int prefix)) return false;
                byte[] b = ip.GetAddressBytes();
                int bits = b.Length * 8;
                if (prefix < 0 || prefix > bits) return false;
                byte[] lo = (byte[])b.Clone();
                byte[] hi = (byte[])b.Clone();
                for (int i = prefix; i < bits; i++)
                {
                    int bi = i / 8, off = 7 - (i % 8);
                    lo[bi] = (byte)(lo[bi] & ~(1 << off));
                    hi[bi] = (byte)(hi[bi] | (1 << off));
                }
                rule = new IpRule(lo, hi);
                return true;
            }
            if (text.Contains('-'))
            {
                var parts = text.Split('-', 2);
                if (!IPAddress.TryParse(parts[0].Trim(), out var a)) return false;
                if (!IPAddress.TryParse(parts[1].Trim(), out var b)) return false;
                byte[] ab = a.GetAddressBytes(), bb = b.GetAddressBytes();
                if (ab.Length != bb.Length) return false;
                rule = Cmp(ab, bb) <= 0 ? new IpRule(ab, bb) : new IpRule(bb, ab);
                return true;
            }
            if (IPAddress.TryParse(text, out var single))
            {
                byte[] sb = single.GetAddressBytes();
                rule = new IpRule(sb, (byte[])sb.Clone());
                return true;
            }
        }
        catch { /* malformed -> no rule */ }
        return false;
    }

    public bool Contains(ReadOnlySpan<byte> addr)
    {
        if (Low is null || addr.Length != Low.Length) return false;
        return Cmp(Low, addr) <= 0 && Cmp(addr, High) <= 0;
    }

    private static int Cmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
            if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
        return a.Length - b.Length;
    }
}

/// <summary>The connection facts a filter is evaluated against.</summary>
public readonly record struct MatchContext(
    string ProcessName,
    string ExecutablePath,
    IPAddress? RemoteIp,
    int RemotePort,
    int LocalPort,
    bool IsTcp,
    bool Outbound,
    string WindowsUser,
    string Adapter,
    string RemoteHost);

/// <summary>
/// Pure filter evaluation. A filter matches when every specified criterion matches;
/// list criteria (IPs, domains) match if any entry matches. Domains match by hostname
/// (with wildcard); the optional <paramref name="domainIp"/> callback lets the engine
/// also match domain-resolved IPs when no hostname is known (e.g. on the packet path).
/// </summary>
public static class FilterMatcher
{
    public static bool Matches(NetworkFilter f, in MatchContext c, Func<IPAddress, bool>? domainIp = null)
    {
        if (!f.HasAnyCriteria) return false;

        if (f.Direction == FilterDirection.Upload && !c.Outbound) return false;
        if (f.Direction == FilterDirection.Download && c.Outbound) return false;
        if (f.Protocol == FilterProtocol.Tcp && !c.IsTcp) return false;
        if (f.Protocol == FilterProtocol.Udp && c.IsTcp) return false;

        if (HasText(f.AppName) && !Contains(c.ProcessName, f.AppName)) return false;
        if (HasText(f.ExecutablePath) &&
            !string.Equals(c.ExecutablePath, LimitRule.NormalizePath(f.ExecutablePath), StringComparison.OrdinalIgnoreCase))
            return false;
        if (HasText(f.WindowsUser) && !Contains(c.WindowsUser, f.WindowsUser)) return false;
        if (HasText(f.Adapter) && !Contains(c.Adapter, f.Adapter)) return false;

        if (HasText(f.Ports))
        {
            var ranges = ParsePorts(f.Ports);
            if (ranges.Count > 0 && !(InRanges(c.RemotePort, ranges) || InRanges(c.LocalPort, ranges)))
                return false;
        }

        var ipRules = new List<IpRule>();
        foreach (var s in f.IpRules)
            if (IpRule.TryParse(s, out var r)) ipRules.Add(r);
        if (ipRules.Count > 0)
        {
            if (c.RemoteIp is null) return false;
            byte[] ab = c.RemoteIp.GetAddressBytes();
            bool any = false;
            foreach (var r in ipRules) if (r.Contains(ab)) { any = true; break; }
            if (!any) return false;
        }

        var domains = new List<string>();
        foreach (var d in f.Domains) if (HasText(d)) domains.Add(d);
        if (domains.Count > 0)
        {
            bool any = false;
            foreach (var d in domains) if (DomainMatches(d, c.RemoteHost)) { any = true; break; }
            if (!any && domainIp is not null && c.RemoteIp is not null) any = domainIp(c.RemoteIp);
            if (!any) return false;
        }

        return true;
    }

    public static List<(int Lo, int Hi)> ParsePorts(string text)
    {
        var list = new List<(int, int)>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in text.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            if (t.Contains('-'))
            {
                var p = t.Split('-', 2);
                if (int.TryParse(p[0], out int a) && int.TryParse(p[1], out int b) && a >= 0 && b >= 0 && a <= 65535 && b <= 65535)
                    list.Add((Math.Min(a, b), Math.Max(a, b)));
            }
            else if (int.TryParse(t, out int n) && n >= 0 && n <= 65535)
            {
                list.Add((n, n));
            }
        }
        return list;
    }

    public static bool DomainMatches(string pattern, string host)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(pattern)) return false;
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        pattern = pattern.Trim().TrimEnd('.').ToLowerInvariant();
        if (pattern.StartsWith("*."))
        {
            string suffix = pattern.Substring(2);
            return suffix.Length > 0 && host.EndsWith("." + suffix);
        }
        return host == pattern || host.EndsWith("." + pattern);
    }

    private static bool InRanges(int port, List<(int Lo, int Hi)> ranges)
    {
        foreach (var r in ranges) if (port >= r.Lo && port <= r.Hi) return true;
        return false;
    }

    private static bool HasText(string? s) => !string.IsNullOrWhiteSpace(s);

    private static bool Contains(string? hay, string needle) =>
        hay is not null && hay.IndexOf(needle.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
}

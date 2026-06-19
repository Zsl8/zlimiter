using System.Collections.Concurrent;
using System.Net;

namespace ZLimiter.Service;

/// <summary>
/// Resolves the domains used by active filters to current IP addresses, cached and
/// refreshed in the background. The engine matches a packet's remote IP against these
/// sets to enforce domain filters at the packet layer.
///
/// Limitations (documented for users): a domain can map to many rotating CDN IPs, so a
/// snapshot may miss some; wildcards (*.x) are resolved via the apex only; and modern
/// encrypted traffic (DoH / encrypted SNI) may not reveal a hostname at all. This is
/// best-effort by design; see the README "Filters" notes for details.
/// </summary>
public sealed class DomainResolver : IDisposable
{
    private readonly ConcurrentDictionary<string, IPAddress[]> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private volatile HashSet<string> _patterns = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public void Start() => _loop ??= Task.Run(RefreshLoop);

    /// <summary>Updates the set of domain patterns to keep resolved; new ones resolve immediately.</summary>
    public void SetPatterns(IEnumerable<string> patterns)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in patterns)
            if (!string.IsNullOrWhiteSpace(p)) set.Add(p.Trim());
        _patterns = set;

        foreach (var key in _cache.Keys)
            if (!set.Contains(key)) _cache.TryRemove(key, out _);

        foreach (var p in set)
            if (!_cache.ContainsKey(p)) _ = ResolveOne(p);
    }

    /// <summary>Current resolved IPs for a domain pattern (empty if unresolved).</summary>
    public IReadOnlyList<IPAddress> GetIps(string pattern) =>
        _cache.TryGetValue(pattern.Trim(), out var ips) ? ips : Array.Empty<IPAddress>();

    private async Task RefreshLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            foreach (var pattern in _patterns)
                await ResolveOne(pattern).ConfigureAwait(false);

            try { await Task.Delay(TimeSpan.FromMinutes(5), _cts.Token).ConfigureAwait(false); }
            catch { break; }
        }
    }

    private async Task ResolveOne(string pattern)
    {
        string name = ResolvableName(pattern);
        if (name.Length == 0) return;
        try
        {
            var ips = await Dns.GetHostAddressesAsync(name).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            if (ips.Length > 0) _cache[pattern] = ips;
        }
        catch { /* unresolved -> keep any previous value */ }
    }

    private static string ResolvableName(string pattern)
    {
        pattern = pattern.Trim().TrimEnd('.');
        return pattern.StartsWith("*.") ? pattern.Substring(2) : pattern;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
    }
}

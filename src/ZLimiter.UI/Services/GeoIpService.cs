using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using ZLimiter.Core.Ipc;

namespace ZLimiter.UI.Services;

/// <summary>
/// Optional GeoIP lookups for remote IPs. Off unless enabled. Lookups run only in the UI
/// (never on the service's monitoring/packet path), are bounded in concurrency, cached to
/// disk, and only performed for PUBLIC addresses - private/loopback IPs are never sent
/// anywhere. The data source is the free ip-api.com endpoint (no account required); only
/// the IP is sent, and only when the user opts in. Results are reused from the cache.
/// </summary>
public sealed class GeoIpService : IDisposable
{
    private readonly ConcurrentDictionary<string, string> _cache = new();
    private readonly ConcurrentDictionary<string, byte> _inflight = new();
    private readonly SemaphoreSlim _sem = new(3, 3);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private readonly string _cachePath;
    private readonly object _saveGate = new();

    public bool Enabled { get; set; }

    public GeoIpService()
    {
        string dir = IpcConstants.DataDirectory;
        try { Directory.CreateDirectory(dir); } catch { /* ignore */ }
        _cachePath = Path.Combine(dir, "geoip-cache.json");
        Load();
    }

    /// <summary>Returns a cached "City, Country" (or "") and triggers a background lookup on a miss.</summary>
    public string Lookup(string? ip)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(ip)) return string.Empty;
        if (_cache.TryGetValue(ip, out var v)) return v;
        if (!IsPublic(ip)) { _cache[ip] = string.Empty; return string.Empty; }
        if (_inflight.TryAdd(ip, 0)) _ = ResolveAsync(ip);
        return string.Empty;
    }

    private async Task ResolveAsync(string ip)
    {
        await _sem.WaitAsync().ConfigureAwait(false);
        bool changed = false;
        try
        {
            string json = await _http.GetStringAsync($"http://ip-api.com/json/{ip}?fields=status,country,city").ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string loc = string.Empty;
            if (root.TryGetProperty("status", out var st) && st.GetString() == "success")
            {
                string country = root.TryGetProperty("country", out var c) ? (c.GetString() ?? string.Empty) : string.Empty;
                string city = root.TryGetProperty("city", out var ci) ? (ci.GetString() ?? string.Empty) : string.Empty;
                loc = string.IsNullOrEmpty(city) ? country : string.IsNullOrEmpty(country) ? city : city + ", " + country;
            }
            _cache[ip] = loc;
            changed = true;
        }
        catch { /* transient; allow a later retry */ }
        finally
        {
            _inflight.TryRemove(ip, out _);
            _sem.Release();
        }
        if (changed) Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_cachePath));
            if (map is null) return;
            foreach (var kv in map) _cache[kv.Key] = kv.Value;
        }
        catch { /* ignore a corrupt cache */ }
    }

    private void Save()
    {
        lock (_saveGate)
        {
            try { File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache)); }
            catch { /* ignore */ }
        }
    }

    private static bool IsPublic(string addr)
    {
        if (!IPAddress.TryParse(addr, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return false;
        byte[] b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            if (b[0] == 10) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 0 || b[0] >= 224) return false; // unspecified / multicast / reserved
            return true;
        }
        return !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal && !ip.IsIPv6Multicast;
    }

    public void Dispose()
    {
        _http.Dispose();
        _sem.Dispose();
    }
}

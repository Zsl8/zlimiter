using System.Collections.Concurrent;
using System.Net;
using ZLimiter.Core.Models;

namespace ZLimiter.Service;

/// <summary>
/// Aggregates raw ETW connection samples into live 5-tuple connections and emits
/// created/closed lifecycle events. Lock-free: samples arrive on the ETW pump thread,
/// the worker reads snapshots/events on its own thread. Reverse-DNS is best-effort and
/// bounded; only public addresses are looked up. Nothing here leaves the machine.
/// </summary>
public sealed class ConnectionTracker
{
    private const int MaxTrackedConnections = 10000;

    private readonly record struct ConnKey(int Pid, bool Tcp, int LocalPort, IPAddress Remote, int RemotePort);

    private sealed class ConnState
    {
        public string Key = string.Empty;
        public int Pid;
        public bool Tcp;
        public int LocalPort;
        public string RemoteAddr = string.Empty;
        public int RemotePort;
        public string RemoteHost = string.Empty;
        public long Sent;
        public long Recv;
        public long FirstSeen;
        public long LastSeen;
        public int Status; // 0 = active, 1 = closed
    }

    private readonly ConcurrentDictionary<ConnKey, ConnState> _map = new();
    private readonly ConcurrentQueue<(long Ts, bool IsClose, ConnectionInfo Conn)> _events = new();

    private readonly ConcurrentDictionary<string, string> _hostCache = new();
    private readonly ConcurrentDictionary<string, byte> _resolving = new();
    private readonly SemaphoreSlim _hostSem = new(4, 4);

    public void OnSample(EtwNetworkMonitor.ConnSample s)
    {
        if (s.RemoteAddr is null || s.Pid <= 0) return;

        var key = new ConnKey(s.Pid, s.IsTcp, s.LocalPort, s.RemoteAddr, s.RemotePort);

        // Hard cap so a flood of short-lived UDP endpoints can't grow unbounded.
        if (!_map.ContainsKey(key) && _map.Count >= MaxTrackedConnections) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool created = false;
        var st = _map.GetOrAdd(key, k =>
        {
            created = true;
            string addr = k.Remote.ToString();
            return new ConnState
            {
                Pid = k.Pid,
                Tcp = k.Tcp,
                LocalPort = k.LocalPort,
                RemoteAddr = addr,
                RemotePort = k.RemotePort,
                FirstSeen = now,
                LastSeen = now,
                Status = 0,
                Key = $"{k.Pid}|{(k.Tcp ? 0 : 1)}|{k.LocalPort}|{addr}|{k.RemotePort}|{now}"
            };
        });

        if (s.BytesSent != 0) Interlocked.Add(ref st.Sent, s.BytesSent);
        if (s.BytesReceived != 0) Interlocked.Add(ref st.Recv, s.BytesReceived);
        Interlocked.Exchange(ref st.LastSeen, now);

        if (created)
        {
            ResolveHost(st);
            _events.Enqueue((now, false, BuildInfo(st)));
        }

        if (s.Kind == 2 && Interlocked.Exchange(ref st.Status, 1) == 0)
            _events.Enqueue((now, true, BuildInfo(st)));
    }

    /// <summary>Point-in-time copy of every tracked connection (name/path filled by the worker).</summary>
    public List<ConnectionInfo> SnapshotConnections()
    {
        var list = new List<ConnectionInfo>(_map.Count);
        foreach (var st in _map.Values)
        {
            if (st.RemoteHost.Length == 0 && _hostCache.TryGetValue(st.RemoteAddr, out var h) && h.Length > 0)
                st.RemoteHost = h;
            list.Add(BuildInfo(st));
        }
        return list;
    }

    /// <summary>Drains pending created/closed events (name/path filled by the worker).</summary>
    public List<(long Ts, bool IsClose, ConnectionInfo Conn)> DrainEvents()
    {
        var list = new List<(long, bool, ConnectionInfo)>();
        while (_events.TryDequeue(out var e)) list.Add(e);
        return list;
    }

    /// <summary>Marks active connections idle past the threshold as closed, emitting a close event.</summary>
    public void IdleSweep(int idleSeconds)
    {
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - idleSeconds;
        foreach (var st in _map.Values)
        {
            if (st.Status == 0 && Interlocked.Read(ref st.LastSeen) < cutoff &&
                Interlocked.Exchange(ref st.Status, 1) == 0)
            {
                _events.Enqueue((DateTimeOffset.UtcNow.ToUnixTimeSeconds(), true, BuildInfo(st)));
            }
        }
    }

    /// <summary>Evicts long-closed connections from memory (history lives in the DB).</summary>
    public void DropOldClosed(int keepSeconds)
    {
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - keepSeconds;
        foreach (var kv in _map)
            if (kv.Value.Status == 1 && Interlocked.Read(ref kv.Value.LastSeen) < cutoff)
                _map.TryRemove(kv.Key, out _);
    }

    private static ConnectionInfo BuildInfo(ConnState st) => new()
    {
        Key = st.Key,
        Pid = st.Pid,
        Protocol = st.Tcp ? ConnProtocol.Tcp : ConnProtocol.Udp,
        LocalPort = st.LocalPort,
        RemoteAddress = st.RemoteAddr,
        RemoteHost = st.RemoteHost,
        RemotePort = st.RemotePort,
        BytesSent = Interlocked.Read(ref st.Sent),
        BytesReceived = Interlocked.Read(ref st.Recv),
        FirstSeenUnix = st.FirstSeen,
        LastSeenUnix = Interlocked.Read(ref st.LastSeen),
        Status = (ConnStatus)st.Status
    };

    private void ResolveHost(ConnState st)
    {
        string addr = st.RemoteAddr;
        if (_hostCache.TryGetValue(addr, out var cached)) { st.RemoteHost = cached; return; }
        if (!ShouldResolve(addr)) { _hostCache[addr] = string.Empty; return; }
        if (_resolving.TryAdd(addr, 0)) _ = ResolveAsync(addr);
    }

    private async Task ResolveAsync(string addr)
    {
        await _hostSem.WaitAsync().ConfigureAwait(false);
        try
        {
            var entry = await Dns.GetHostEntryAsync(addr).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            _hostCache[addr] = entry.HostName ?? string.Empty;
        }
        catch { _hostCache[addr] = string.Empty; }
        finally { _hostSem.Release(); _resolving.TryRemove(addr, out _); }
    }

    private static bool ShouldResolve(string addr)
    {
        if (!IPAddress.TryParse(addr, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return false;
        byte[] b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            if (b[0] == 10) return false;                       // 10.0.0.0/8
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false; // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return false;       // 192.168.0.0/16
            if (b[0] == 169 && b[1] == 254) return false;       // link-local
            if (b[0] == 0 || b[0] >= 224) return false;         // unspecified / multicast
            return true;
        }
        return !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal;       // skip fe80::/fec0::
    }
}

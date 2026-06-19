using System.Collections.Concurrent;
using ZLimiter.Core.Filtering;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Limiting;
using ZLimiter.Core.Models;
using ZLimiter.Core.Native;
using ZLimiter.Core.Util;

namespace ZLimiter.Service;

/// <summary>
/// The real traffic-shaping engine. It opens one WinDivert NETWORK-layer handle,
/// pulls every IP packet into user space, attributes it to a PID via the local port,
/// and — for processes that have an active rule — either delays the packet through a
/// per-direction token bucket (rate limit) or drops it (block). Everything else is
/// re-injected immediately, so only the targeted process is affected.
///
/// Multiple worker threads share the handle so a delayed packet on one thread never
/// stalls unrelated traffic. WinDivert recv/send are thread-safe.
/// </summary>
public sealed class LimiterEngine : IDisposable
{
    private sealed class PidBuckets
    {
        public required TokenBucket Download;
        public required TokenBucket Upload;
        public bool Block;
        public string Path = string.Empty;
    }

    /// <summary>A filter-scoped rule compiled for fast per-packet matching.</summary>
    private sealed class CompiledFilterRule
    {
        public bool Block;
        public bool Ignore;
        public TokenBucket? Download;
        public TokenBucket? Upload;
        public readonly List<IpRule> Ips = new();
        public List<(int Lo, int Hi)> Ports = new();
        public bool HasPorts;
        public bool HasAddressCriterion;
        public FilterProtocol Protocol;
        public FilterDirection Direction;
        public string PathConstraint = string.Empty;
        public string AppName = string.Empty;
    }

    private readonly ProcessResolver _resolver;
    private readonly ILoggerLike _log;

    private IntPtr _handle = WinDivert.InvalidHandle;
    private readonly List<Thread> _workers = new();
    private volatile bool _running;

    private volatile Dictionary<ushort, int> _portToPid = new();
    private readonly ConcurrentDictionary<int, PidBuckets> _pidBuckets = new();
    private volatile List<LimitRule> _rules = new();
    private volatile Dictionary<int, string[]> _serviceKeys = new();
    private volatile List<NetworkFilter> _filters = new();
    private volatile List<CompiledFilterRule> _compiled = new();
    private readonly ConcurrentDictionary<string, (TokenBucket Down, TokenBucket Up)> _filterBuckets = new();
    private readonly DomainResolver _domains = new();
    private volatile HashSet<int> _ignoredPids = new();
    private volatile bool _globalBlock;
    private volatile bool _globalIgnoreEnforce;
    private volatile HashSet<string> _askBlockPaths = new();
    private volatile HashSet<int> _askBlockPids = new();
    private volatile bool _globalDownActive;
    private volatile bool _globalUpActive;
    private readonly TokenBucket _globalDown = new(0);
    private readonly TokenBucket _globalUp = new(0);

    public EngineStatus Status { get; } = new();

    public LimiterEngine(ProcessResolver resolver, ILoggerLike log)
    {
        _resolver = resolver;
        _log = log;
    }

    /// <summary>
    /// Opens the WinDivert handle and starts the worker pool. If WinDivert is missing
    /// or the driver can't load, shaping is marked unavailable and the engine becomes
    /// a no-op (monitoring still works). Returns true if shaping is live.
    /// </summary>
    public bool Start()
    {
        if (_running) return Status.ShapingAvailable;

        try
        {
            // "ip or ipv6" => all IP traffic. Priority 0. No special flags.
            _handle = WinDivert.WinDivertOpen("ip or ipv6", WinDivert.Layer.Network, 0, WinDivert.OpenFlags.None);

            if (_handle == WinDivert.InvalidHandle || _handle == IntPtr.Zero)
            {
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                Status.ShapingAvailable = false;
                Status.Detail = $"WinDivertOpen failed (Win32 error {err}). " +
                                "Confirm WinDivert.dll + WinDivert64.sys are next to the service and that it runs elevated.";
                _log.Warn(Status.Detail);
                return false;
            }

            // Bigger kernel queues reduce drops while packets sit in user space being shaped.
            WinDivert.WinDivertSetParam(_handle, WinDivert.Param.QueueLength, 8192UL);
            WinDivert.WinDivertSetParam(_handle, WinDivert.Param.QueueTime, 2000UL);
            WinDivert.WinDivertSetParam(_handle, WinDivert.Param.QueueSize, 16UL * 1024 * 1024);

            _running = true;

            int workerCount = Math.Clamp(Environment.ProcessorCount, 2, 8);
            for (int i = 0; i < workerCount; i++)
            {
                var t = new Thread(WorkerLoop) { IsBackground = true, Name = $"ZLimiter-Shaper-{i}" };
                t.Start();
                _workers.Add(t);
            }

            Status.ShapingAvailable = true;
            Status.BlockingAvailable = true;
            Status.Detail = $"WinDivert engine online with {workerCount} workers.";
            _log.Info(Status.Detail);
            _domains.Start();
            return true;
        }
        catch (DllNotFoundException)
        {
            Status.ShapingAvailable = false;
            Status.Detail = "WinDivert.dll not found. Place WinDivert.dll + WinDivert64.sys next to ZLimiter.Service.exe.";
            _log.Warn(Status.Detail);
            return false;
        }
        catch (Exception ex)
        {
            Status.ShapingAvailable = false;
            Status.Detail = "Failed to start shaping engine: " + ex.Message;
            _log.Error(Status.Detail, ex);
            return false;
        }
    }

    /// <summary>
    /// Replaces the active rule set (called when the UI/service changes rules). The caller is
    /// expected to pass only the ENABLED, in-effect rules; disabled rules must never appear here.
    /// As defence-in-depth the per-packet path also skips any rule whose Enabled flag is false.
    /// </summary>
    public void UpdateRules(List<LimitRule> rules)
    {
        _rules = rules ?? new List<LimitRule>();
        int enforceable = 0, disabled = 0;
        foreach (var r in _rules)
        {
            if (!r.Enabled) { disabled++; continue; }
            if (r.Unlimited) continue;
            if (r.IsEnforcedDeny ||
                (!r.IsBlockRule && (r.DownloadLimitBytesPerSec > 0 || r.UploadLimitBytesPerSec > 0)) ||
                r.Type == RuleType.Ignore)
                enforceable++;
        }

        // Canary: a disabled rule should never reach the active set. If one does, it would be
        // wrongly enforced were it not for the per-packet Enabled guard - so flag it loudly.
        if (disabled > 0)
            _log.Warn($"Engine received {disabled} DISABLED rule(s) in the active set - they will NOT be " +
                      "enforced (filtered per packet), but the service should have excluded them. Investigate the push path.");

        if (Status.ShapingAvailable)
            _log.Info($"Engine rules updated: {_rules.Count} active rule(s), {enforceable} enforceable at the packet layer.");
        else if (enforceable > 0)
            _log.Warn($"Engine rules updated: {enforceable} enforceable rule(s) present, but shaping is OFFLINE " +
                      $"({Status.Detail}). Limits/blocks will NOT apply until the engine runs elevated with WinDivert present.");
    }

    /// <summary>Maps each PID to its service rule keys ("service:name"), for service-targeted rules.</summary>
    public void UpdateServiceKeys(Dictionary<int, string[]> map) => _serviceKeys = map ?? new Dictionary<int, string[]>();

    /// <summary>Paths to temporarily block while their Ask-mode decision is pending.</summary>
    public void UpdateAskBlock(HashSet<string> paths) => _askBlockPaths = paths ?? new HashSet<string>();

    /// <summary>Replaces the active filter set and updates which domains are kept resolved.</summary>
    public void UpdateFilters(List<NetworkFilter> filters)
    {
        _filters = filters ?? new List<NetworkFilter>();
        var patterns = new List<string>();
        foreach (var f in _filters)
            if (f.Enabled)
                foreach (var d in f.Domains)
                    if (!string.IsNullOrWhiteSpace(d)) patterns.Add(d);
        _domains.SetPatterns(patterns);
    }

    /// <summary>
    /// Rebuilds port→PID attribution and the per-PID bucket map from a port map the
    /// caller already built (shared with the monitor to avoid querying twice). Call
    /// once per sampling tick. Buckets persist across calls so token state isn't reset;
    /// only rates change. PIDs that no longer match any rule lose their buckets.
    /// </summary>
    public void RefreshAttribution(Dictionary<ushort, int> portMap)
    {
        _portToPid = portMap;

        if (!Status.ShapingAvailable)
            return;

        // 2) Index ENFORCED rules by normalized path. Only Deny blocks and real caps
        //    are enforced; Allow/Ask block rules pass through (display-only intent).
        var rulesByPath = new Dictionary<string, LimitRule>();
        foreach (var r in _rules)
        {
            if (!r.Enabled || r.Unlimited) continue;
            if (r.IsBlockRule)
            {
                if (r.BlockMode == BlockMode.Deny)
                    rulesByPath[LimitRule.NormalizePath(r.ExecutablePath)] = r;
            }
            else if (r.DownloadLimitBytesPerSec > 0 || r.UploadLimitBytesPerSec > 0)
            {
                rulesByPath[LimitRule.NormalizePath(r.ExecutablePath)] = r;
            }
        }

        // 3) For every PID that currently owns a connection, see if a rule matches.
        var activePids = new HashSet<int>(portMap.Values);
        var stillMatched = new HashSet<int>();

        foreach (int pid in activePids)
        {
            string path = LimitRule.NormalizePath(_resolver.GetPath(pid));
            LimitRule? rule = null;
            if (path.Length > 0) rulesByPath.TryGetValue(path, out rule);
            if (rule is null && _serviceKeys.TryGetValue(pid, out var svcKeys))
                foreach (var k in svcKeys) if (rulesByPath.TryGetValue(k, out rule)) break;
            if (rule is null)
                continue;

            stillMatched.Add(pid);
            var buckets = _pidBuckets.GetOrAdd(pid, _ => new PidBuckets
            {
                Download = new TokenBucket(rule.DownloadLimitBytesPerSec),
                Upload = new TokenBucket(rule.UploadLimitBytesPerSec),
                Path = path
            });

            buckets.Block = rule.IsBlockRule;   // only Deny blocks reach here
            buckets.Download.SetRate(rule.DownloadLimitBytesPerSec);
            buckets.Upload.SetRate(rule.UploadLimitBytesPerSec);
        }

        // 4) Drop buckets for PIDs that exited or no longer match (keeps the hot path lean).
        foreach (int pid in _pidBuckets.Keys)
            if (!stillMatched.Contains(pid))
                _pidBuckets.TryRemove(pid, out _);

        // 5) Ignore exceptions + global rules, then compile filter-scoped rules.
        ComputeIgnoreAndGlobal(portMap);
        CompileFilterRules();
    }

    private void ComputeIgnoreAndGlobal(Dictionary<ushort, int> portMap)
    {
        var ignoredPaths = new HashSet<string>();
        bool gBlock = false; long gDown = 0, gUp = 0; bool gLimit = false; bool gIgnoreEnforce = false;

        foreach (var r in _rules)
        {
            if (!r.Enabled) continue;
            if (r.Type == RuleType.Ignore)
            {
                // Only enforcement-scoped ignore exempts the packet path; filter-targeted
                // ignore is handled by ignore-filters in CompileFilterRules.
                if (!r.IgnoreScope.HasFlag(IgnoreScope.Enforcement)) continue;
                if (r.ExecutablePath.StartsWith("filter:", StringComparison.OrdinalIgnoreCase)) continue;
                if (r.ExecutablePath.StartsWith("global:", StringComparison.OrdinalIgnoreCase)) { gIgnoreEnforce = true; continue; }
                string key = LimitRule.NormalizePath(r.ExecutablePath);
                if (key.Length > 0) ignoredPaths.Add(key);
                continue;
            }
            if (!r.ExecutablePath.StartsWith("global:", StringComparison.OrdinalIgnoreCase)) continue;
            if (r.IsBlockRule)
            {
                if (r.BlockMode == BlockMode.Deny) gBlock = true;
            }
            else
            {
                if (r.DownloadLimitBytesPerSec > 0) { gLimit = true; gDown = gDown == 0 ? r.DownloadLimitBytesPerSec : Math.Min(gDown, r.DownloadLimitBytesPerSec); }
                if (r.UploadLimitBytesPerSec > 0) { gLimit = true; gUp = gUp == 0 ? r.UploadLimitBytesPerSec : Math.Min(gUp, r.UploadLimitBytesPerSec); }
            }
        }

        var ignoredPids = new HashSet<int>();
        if (ignoredPaths.Count > 0)
            foreach (int pid in new HashSet<int>(portMap.Values))
                if (pid > 0 && ignoredPaths.Contains(LimitRule.NormalizePath(_resolver.GetPath(pid))))
                    ignoredPids.Add(pid);

        var askBlockPids = new HashSet<int>();
        if (_askBlockPaths.Count > 0)
            foreach (int pid in new HashSet<int>(portMap.Values))
                if (pid > 0 && _askBlockPaths.Contains(LimitRule.NormalizePath(_resolver.GetPath(pid))))
                    askBlockPids.Add(pid);
        _askBlockPids = askBlockPids;

        _ignoredPids = ignoredPids;
        _globalIgnoreEnforce = gIgnoreEnforce;
        _globalBlock = gBlock;
        _globalDownActive = gLimit && gDown > 0;
        _globalUpActive = gLimit && gUp > 0;
        if (_globalDownActive) _globalDown.SetRate(gDown);
        if (_globalUpActive) _globalUp.SetRate(gUp);
    }

    private void CompileFilterRules()
    {
        var compiled = new List<CompiledFilterRule>();
        var activeKeys = new HashSet<string>();

        foreach (var rule in _rules)
        {
            if (!rule.Enabled || rule.Unlimited || string.IsNullOrEmpty(rule.FilterId)) continue;

            NetworkFilter? filter = null;
            foreach (var f in _filters)
                if (f.Enabled && f.Id == rule.FilterId) { filter = f; break; }
            if (filter is null || !filter.HasAnyCriteria) continue;

            bool ignore = rule.Type == RuleType.Ignore && rule.IgnoreScope.HasFlag(IgnoreScope.Enforcement);
            bool block = !ignore && rule.IsBlockRule && rule.BlockMode == BlockMode.Deny;
            bool limit = !ignore && rule.Type != RuleType.Ignore && !rule.IsBlockRule
                         && (rule.DownloadLimitBytesPerSec > 0 || rule.UploadLimitBytesPerSec > 0);
            if (!ignore && !block && !limit) continue;

            var cf = new CompiledFilterRule
            {
                Block = block,
                Ignore = ignore,
                Protocol = filter.Protocol,
                Direction = filter.Direction,
                AppName = (filter.AppName ?? string.Empty).Trim(),
                Ports = FilterMatcher.ParsePorts(filter.Ports)
            };
            cf.HasPorts = cf.Ports.Count > 0;

            // If the rule targets a real app (not a synthetic filter-only rule), that app path
            // is an extra constraint so e.g. "limit Chrome to youtube" only touches Chrome.
            string rulePath = rule.ExecutablePath.StartsWith("filter:", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : LimitRule.NormalizePath(rule.ExecutablePath);
            cf.PathConstraint = rulePath.Length > 0 ? rulePath : LimitRule.NormalizePath(filter.ExecutablePath);

            bool hasIpText = false;
            foreach (var srule in filter.IpRules)
                if (!string.IsNullOrWhiteSpace(srule))
                {
                    hasIpText = true;
                    if (IpRule.TryParse(srule, out var r)) cf.Ips.Add(r);
                }

            bool hasDomain = false;
            foreach (var dom in filter.Domains)
            {
                if (string.IsNullOrWhiteSpace(dom)) continue;
                hasDomain = true;
                foreach (var ip in _domains.GetIps(dom))
                    if (IpRule.TryParse(ip.ToString(), out var r)) cf.Ips.Add(r);
            }
            cf.HasAddressCriterion = hasIpText || hasDomain;

            if (limit)
            {
                string key = rule.ExecutablePath;
                activeKeys.Add(key);
                var buckets = _filterBuckets.GetOrAdd(key,
                    _ => (new TokenBucket(rule.DownloadLimitBytesPerSec), new TokenBucket(rule.UploadLimitBytesPerSec)));
                buckets.Down.SetRate(rule.DownloadLimitBytesPerSec);
                buckets.Up.SetRate(rule.UploadLimitBytesPerSec);
                cf.Download = buckets.Down;
                cf.Upload = buckets.Up;
            }

            compiled.Add(cf);
        }

        foreach (var key in _filterBuckets.Keys)
            if (!activeKeys.Contains(key)) _filterBuckets.TryRemove(key, out _);

        _compiled = compiled;
    }

    private bool MatchesCompiled(CompiledFilterRule cf, byte[] packet, int len, bool ipv6, bool outbound,
        PacketParser.PortInfo ports, ushort localPort, ushort remotePort, int pid, ref string? path)
    {
        if (cf.Direction == FilterDirection.Upload && !outbound) return false;
        if (cf.Direction == FilterDirection.Download && outbound) return false;
        if (cf.Protocol == FilterProtocol.Tcp && !ports.IsTcp) return false;
        if (cf.Protocol == FilterProtocol.Udp && ports.IsTcp) return false;

        if (cf.HasPorts && !(InRanges(remotePort, cf.Ports) || InRanges(localPort, cf.Ports)))
            return false;

        if (cf.PathConstraint.Length != 0 || cf.AppName.Length != 0)
        {
            if (pid == 0) return false;
            path ??= LimitRule.NormalizePath(_resolver.GetPath(pid));
            if (cf.PathConstraint.Length != 0 &&
                !string.Equals(path, cf.PathConstraint, StringComparison.OrdinalIgnoreCase)) return false;
            if (cf.AppName.Length != 0 &&
                _resolver.GetName(pid).IndexOf(cf.AppName, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }

        if (cf.HasAddressCriterion)
        {
            if (cf.Ips.Count == 0) return false; // address-based filter with nothing resolved yet
            ReadOnlySpan<byte> rip = PacketParser.RemoteIp(packet, len, ipv6, outbound);
            if (rip.Length == 0) return false;
            bool any = false;
            foreach (var r in cf.Ips) if (r.Contains(rip)) { any = true; break; }
            if (!any) return false;
        }

        return true;
    }

    private static bool InRanges(int port, List<(int Lo, int Hi)> ranges)
    {
        foreach (var r in ranges) if (port >= r.Lo && port <= r.Hi) return true;
        return false;
    }

    private void WorkerLoop()
    {
        byte[] packet = new byte[WinDivert.MaxPacketSize];
        byte[] addr = new byte[WinDivert.AddressSize];

        while (_running)
        {
            if (!WinDivert.WinDivertRecv(_handle, packet, (uint)packet.Length, out uint recvLen, addr))
            {
                if (!_running) break;
                // Transient error (e.g. ERROR_INSUFFICIENT_BUFFER on a jumbo frame).
                // Brief yield avoids a busy spin; then keep going.
                Thread.Sleep(1);
                continue;
            }

            int len = (int)recvLen;

            // Loopback is never throttled; pass it straight back.
            if (WinDivert.IsLoopback(addr))
            {
                Reinject(packet, len, addr);
                continue;
            }

            bool outbound = WinDivert.IsOutbound(addr);
            bool ipv6 = WinDivert.IsIPv6(addr);

            var ports = PacketParser.TryGetPorts(packet, len, ipv6);
            if (!ports.Parsed)
            {
                Reinject(packet, len, addr); // ICMP etc.
                continue;
            }

            ushort localPort = outbound ? ports.SrcPort : ports.DstPort;
            ushort remotePort = outbound ? ports.DstPort : ports.SrcPort;
            _portToPid.TryGetValue(localPort, out int pid);

            // Ignore exception: these apps are never blocked or throttled.
            if (pid != 0 && _ignoredPids.Contains(pid))
            {
                Reinject(packet, len, addr);
                continue;
            }

            // Ask mode: temporarily drop traffic while the user's decision is pending.
            if (pid != 0 && _askBlockPids.Contains(pid))
                continue;

            // Global "ignore from enforcement" pauses all limits/blocks.
            if (_globalIgnoreEnforce)
            {
                Reinject(packet, len, addr);
                continue;
            }

            // Global kill-switch.
            if (_globalBlock)
                continue;

            bool drop = false;
            bool ignorePacket = false;
            TokenBucket? bucket = null;

            // Filter-scoped rules (ignore / block / limit) on IP / port / protocol / direction / domain / app.
            var compiled = _compiled;
            if (compiled.Count != 0)
            {
                string? path = null;
                foreach (var cf in compiled)
                {
                    if (!MatchesCompiled(cf, packet, len, ipv6, outbound, ports, localPort, remotePort, pid, ref path))
                        continue;
                    if (cf.Ignore) { ignorePacket = true; break; }
                    if (cf.Block) { drop = true; break; }
                    bucket ??= outbound ? cf.Upload : cf.Download;
                }
            }

            if (ignorePacket)
            {
                Reinject(packet, len, addr);
                continue;
            }

            // Whole-app rules (existing per-PID attribution).
            if (!drop && pid != 0 && _pidBuckets.TryGetValue(pid, out var pb))
            {
                if (pb.Block) drop = true;
                else bucket ??= outbound ? pb.Upload : pb.Download;
            }

            // Global limit applies to traffic not already shaped by a specific rule.
            if (!drop && bucket is null)
            {
                if (outbound && _globalUpActive) bucket = _globalUp;
                else if (!outbound && _globalDownActive) bucket = _globalDown;
            }

            if (drop)
                continue; // dropped -> zero bandwidth for this packet

            if (bucket is null)
            {
                Reinject(packet, len, addr); // not targeted
                continue;
            }

            // Wait until enough tokens exist for this packet, in bounded sleeps so we
            // stay responsive to shutdown. This delay IS the throttle.
            while (_running && !bucket.TryConsume(len, out int waitMs))
                Thread.Sleep(Math.Min(waitMs, 200));

            Reinject(packet, len, addr);
        }
    }

    private void Reinject(byte[] packet, int len, byte[] addr)
    {
        if (!WinDivert.WinDivertSend(_handle, packet, (uint)len, out _, addr) && _running)
        {
            // A failed send just means that packet is lost; TCP will retransmit.
            // We don't log per-packet to avoid flooding under load.
        }
    }

    public void Dispose()
    {
        _running = false;
        try { _domains.Dispose(); } catch { /* ignore */ }
        if (_handle != WinDivert.InvalidHandle && _handle != IntPtr.Zero)
        {
            try { WinDivert.WinDivertClose(_handle); } catch { /* ignore */ }
            _handle = WinDivert.InvalidHandle;
        }
        foreach (var t in _workers)
            t.Join(TimeSpan.FromMilliseconds(500));
        _workers.Clear();
    }
}

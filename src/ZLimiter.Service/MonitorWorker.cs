using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Filtering;
using ZLimiter.Core.Models;
using ZLimiter.Core.Native;
using ZLimiter.Core.Persistence;
using ZLimiter.Core.Scheduling;
using ZLimiter.Core.Util;

namespace ZLimiter.Service;

/// <summary>
/// The long-running background service. It wires the ETW monitor, the WinDivert
/// shaping engine, the rule store, and the IPC server together, then samples on a
/// fixed cadence to produce the per-process snapshot the UI renders.
/// </summary>
public sealed class MonitorWorker : BackgroundService
{
    private readonly ILogger<MonitorWorker> _logger;
    private readonly ILoggerLike _log;
    private readonly ProcessResolver _resolver = new();
    private readonly ServiceResolver _services = new();
    private readonly EtwNetworkMonitor _monitor = new();
    private readonly RuleStore _store = new();
    private readonly FilterStore _filterStore = new();
    private int _filterTick;
    private HashSet<string> _quotaTripped = new();
    private string _effectiveSig = string.Empty;
    // Set true whenever a rule is added/changed/removed (enable/disable included) so the next
    // tick ALWAYS re-pushes the effective set to the engine. Using a flag instead of resetting
    // _effectiveSig to "" avoids a collision: an empty effective set ALSO has signature "", so
    // disabling the only enabled rule used to compare equal and never reach the engine - the
    // rule kept being enforced until deleted.
    private volatile bool _forceRulePush;
    private int _quotaTick;
    private List<NetworkFilter> _filtersCache = new();
    private HashSet<string> _statsIgnore = new();
    private HashSet<string> _quotaIgnore = new();
    private HashSet<string> _logsIgnore = new();
    private bool _statsIgnoreGlobal, _quotaIgnoreGlobal, _logsIgnoreGlobal;
    private List<NetworkFilter> _logsIgnoreFilters = new();
    private readonly LimiterEngine _engine;
    private readonly IpcServer _ipc;

    // Snapshot state shared with IPC reads. Guarded by _snapshotGate.
    private readonly object _snapshotGate = new();
    private List<ProcessNetInfo> _latestSnapshot = new();

    private Dictionary<int, (long Received, long Sent)> _prevTotals = new();
    private long _prevTicks;

    // Long-term traffic history (SQLite). Deltas accumulate per tick and flush periodically.
    private readonly StatsStore _stats = new();
    private readonly Dictionary<string, (long Down, long Up, string Name)> _usageAccum = new();
    private int _statsTick;

    // Connection history + log (SQLite). Fed by the ETW connection tracker.
    private readonly ConnectionTracker _tracker = new();
    private readonly ConnStore _conn = new();
    private readonly RemoteStore _remoteStore = new();
    private readonly RemoteAdminServer _remoteServer;
    private readonly LocalApiStore _localApiStore = new();
    private readonly LocalApiServer _localApiServer;
    private readonly AskBroker _askBroker;
    private bool _askMode;
    private int _askTimeout = 20;
    private bool _askDefaultAllow;
    private readonly object _ruleEvtGate = new();
    private readonly List<ConnectionEvent> _pendingRuleEvents = new();
    private int _connSnapTick;
    private int _connCleanupTick;

    public MonitorWorker(ILogger<MonitorWorker> logger)
    {
        _logger = logger;
        _log = new LoggerLikeAdapter(logger);
        _engine = new LimiterEngine(_resolver, _log);
        _ipc = new IpcServer(HandleRequest, _log);
        _remoteServer = new RemoteAdminServer(HandleRequest, _log);
        _localApiServer = new LocalApiServer(HandleRequest, _log);
        _askBroker = new AskBroker(
            r => { _store.UpsertRule(r); _forceRulePush = true; },
            e => { try { _conn.InsertEvents(new List<ConnectionEvent> { e }); } catch { /* ignore */ } });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ZLimiter service starting. Data dir: {Dir}", IpcConstants.DataDirectory);

        _monitor.OnConnection = _tracker.OnSample;
        bool monitoring = _monitor.Start();
        if (!monitoring)
            _logger.LogWarning("ETW monitor unavailable: {Err}. Run the service elevated.", _monitor.LastError);

        bool shaping = _engine.Start();
        _engine.Status.MonitoringAvailable = monitoring;
        if (!shaping)
            _logger.LogWarning("Shaping engine offline: {Detail}", _engine.Status.Detail);

        // Apply persisted rules + filters immediately so enforcement is live before the UI
        // connects. Only ENABLED rules are seeded so a rule left disabled before a restart is
        // never enforced; the first tick refines this (schedule/quota) via ApplyEffectiveRules.
        _engine.UpdateRules(_store.LoadRules().Where(r => r.Enabled).ToList());
        _engine.UpdateFilters(_filterStore.LoadFilters());
        _remoteServer.ApplySettings(_remoteStore.Load());
        _localApiServer.ApplySettings(_localApiStore.Load());

        // Serve IPC for the whole service lifetime.
        var ipcTask = _ipc.RunAsync(stoppingToken);

        var settings = _store.LoadSettings();
        int interval = Math.Clamp(settings.SamplingIntervalMs, 250, 5000);
        _prevTicks = Stopwatch.GetTimestamp();

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interval));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    // One bad tick must never kill the service.
                    _logger.LogError(ex, "Sampling tick failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }

        await ipcTask.ConfigureAwait(false);
        _logger.LogInformation("ZLimiter service stopped.");
    }

    private void Tick()
    {
        // One port map per tick, shared with the engine.
        var portMap = Iphlpapi.BuildPortToPidMap();

        // Refresh service ownership occasionally and feed it to the engine for service rules.
        _services.RefreshIfStale(TimeSpan.FromSeconds(10));
        var svcKeys = new Dictionary<int, string[]>();
        foreach (int pid in new HashSet<int>(portMap.Values))
        {
            var keys = _services.GetServiceKeys(pid);
            if (keys.Length > 0) svcKeys[pid] = keys;
        }
        _engine.UpdateServiceKeys(svcKeys);
        _askBroker.Timeout(_askTimeout, _askDefaultAllow);
        _engine.UpdateAskBlock(_askBroker.BlockedPaths());

        // Load rules once and push the effective (enabled + in-schedule + quota-aware) set to the
        // engine BEFORE attribution, so an enable/disable/remove takes effect THIS tick. Disabled
        // rules are excluded here, so attribution below will not build/keep buckets for them.
        var rules = _store.LoadRules();
        ApplyEffectiveRules(rules);

        _engine.RefreshAttribution(portMap);

        long now = Stopwatch.GetTimestamp();
        double elapsedSec = (now - _prevTicks) / (double)Stopwatch.Frequency;
        if (elapsedSec <= 0) elapsedSec = 0.001;
        _prevTicks = now;

        var totals = _monitor.SnapshotTotals();
        // 'rules' was already loaded above (before attribution). Only ENABLED rules are
        // attached to the snapshot below, so the dashboard never shows a disabled rule as active.
        var rulesByPath = new Dictionary<string, LimitRule>();
        foreach (var r in rules)
            if (r.Enabled)
                rulesByPath[LimitRule.NormalizePath(r.ExecutablePath)] = r;

        ComputeIgnoreSets(rules);

        // Union of every PID we've seen move bytes with PIDs holding live connections.
        var pids = new HashSet<int>(totals.Keys);
        foreach (int pid in portMap.Values) pids.Add(pid);

        var list = new List<ProcessNetInfo>(pids.Count);
        foreach (int pid in pids)
        {
            if (pid <= 0) continue;

            totals.TryGetValue(pid, out var cur);
            _prevTotals.TryGetValue(pid, out var prev);

            long dRecv = Math.Max(0, cur.Received - prev.Received);
            long dSent = Math.Max(0, cur.Sent - prev.Sent);

            long downRate = (long)(dRecv / elapsedSec);
            long upRate = (long)(dSent / elapsedSec);

            var (name, path) = _resolver.GetInfo(pid);
            string key = LimitRule.NormalizePath(path);
            rulesByPath.TryGetValue(key, out var rule);
            if (rule is null)
                foreach (var sk in _services.GetServiceKeys(pid))
                    if (rulesByPath.TryGetValue(sk, out rule)) break;

            string serviceNames = _services.GetDisplay(pid);
            string kind = path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0
                ? "Store app"
                : (string.Equals(name, "svchost", StringComparison.OrdinalIgnoreCase) || serviceNames.Length > 0)
                    ? "Service host" : string.Empty;

            if ((dRecv > 0 || dSent > 0) && key.Length > 0 && !(_statsIgnoreGlobal || _statsIgnore.Contains(key)))
            {
                _usageAccum.TryGetValue(key, out var acc);
                _usageAccum[key] = (acc.Down + dRecv, acc.Up + dSent, name);
            }

            list.Add(new ProcessNetInfo
            {
                Pid = pid,
                ProcessName = name,
                ServiceNames = serviceNames,
                Kind = kind,
                ExecutablePath = path,
                DownloadBytesPerSec = downRate,
                UploadBytesPerSec = upRate,
                TotalDownloaded = cur.Received,
                TotalUploaded = cur.Sent,
                IsActive = dRecv > 0 || dSent > 0,
                ActiveRule = rule
            });
        }

        // Forget PIDs that vanished so caches/counters stay bounded.
        foreach (int oldPid in _prevTotals.Keys)
            if (!totals.ContainsKey(oldPid))
            {
                _resolver.Forget(oldPid);
                _monitor.Forget(oldPid);
            }

        _prevTotals = totals;

        // Persist accumulated usage to the stats DB roughly every 15 seconds.
        if (++_statsTick >= 15) { FlushStats(); _statsTick = 0; }

        // Pick up filter edits (written by the UI) roughly every 5 seconds.
        if (++_filterTick >= 5)
        {
            _filterTick = 0;
            _filtersCache = _filterStore.LoadFilters();
            _engine.UpdateFilters(_filtersCache);
            var askSettings = _store.LoadSettings();
            _askMode = askSettings.AskModeEnabled;
            _askTimeout = askSettings.AskTimeoutSeconds;
            _askDefaultAllow = askSettings.AskDefaultAllow;
        }

        ProcessConnections(rulesByPath);

        list.Sort((a, b) =>
            (b.DownloadBytesPerSec + b.UploadBytesPerSec).CompareTo(a.DownloadBytesPerSec + a.UploadBytesPerSec));

        lock (_snapshotGate)
            _latestSnapshot = list;
    }

    /// <summary>
    /// Computes the currently-enforced rule set from schedules and quota usage, then pushes
    /// it to the engine when it changes. Runs in the service, so schedules apply with the UI
    /// closed. Priority rules are advisory (not enforced at the packet layer in this build).
    /// </summary>
    private void ApplyEffectiveRules(List<LimitRule> rules)
    {
        var now = DateTimeOffset.Now;

        if (++_quotaTick >= 5) { _quotaTick = 0; RefreshQuotaTrips(rules, now); }

        var effective = new List<LimitRule>(rules.Count);
        foreach (var r in rules)
        {
            if (!r.Enabled) continue;
            if (!RuleScheduler.IsActive(r.Schedule, now)) continue; // paused by schedule

            switch (r.Type)
            {
                case RuleType.Priority:
                    continue; // advisory only
                case RuleType.Quota:
                    if (r.QuotaBytes > 0 && _quotaTripped.Contains(r.ExecutablePath))
                    {
                        var blocked = r.Clone();
                        blocked.Type = RuleType.Block;
                        blocked.UseTrafficShaping = false;
                        blocked.BlockMode = BlockMode.Deny;
                        effective.Add(blocked);
                    }
                    continue;
                default:
                    effective.Add(r);
                    break;
            }
        }

        string sig = EffectiveSignature(effective);
        bool forced = _forceRulePush;
        if (forced || sig != _effectiveSig)
        {
            _forceRulePush = false;
            _effectiveSig = sig;
            _engine.UpdateRules(effective);
            _logger.LogInformation(
                "Effective rule set pushed to engine: {Count} active rule(s) ({Reason}). Disabled/paused rules are excluded.",
                effective.Count, forced ? "rule add/edit/enable/disable/remove" : "schedule or quota change");
        }
    }

    private void RefreshQuotaTrips(List<LimitRule> rules, DateTimeOffset now)
    {
        var tripped = new HashSet<string>();
        foreach (var r in rules)
        {
            if (r.Type != RuleType.Quota || r.QuotaBytes <= 0 || !r.Enabled) continue;
            if (!RuleScheduler.IsActive(r.Schedule, now)) continue;
            if (_quotaIgnoreGlobal || _quotaIgnore.Contains(r.ExecutablePath)) continue;
            long fromHour = StatsStore.HourDaysAgo(Math.Max(1, r.QuotaPeriodDays));
            if (_stats.GetPathTotal(r.ExecutablePath, fromHour) >= r.QuotaBytes)
                tripped.Add(r.ExecutablePath);
        }
        _quotaTripped = tripped;
    }

    private static string EffectiveSignature(List<LimitRule> rules)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var r in rules)
            sb.Append(r.ExecutablePath).Append('|').Append((int)r.Type).Append('|')
              .Append(r.DownloadLimitBytesPerSec).Append('|').Append(r.UploadLimitBytesPerSec).Append('|')
              .Append((int)r.BlockMode).Append('|').Append(r.FilterId).Append('|')
              .Append(r.Unlimited ? 1 : 0).Append('|')
              // Include IgnoreScope + Enabled so toggling what an Ignore rule exempts (or
              // flipping Enabled) re-pushes to the engine instead of being missed.
              .Append((int)r.IgnoreScope).Append('|').Append(r.Enabled ? 1 : 0).Append(';');
        return sb.ToString();
    }

    private void ComputeIgnoreSets(List<LimitRule> rules)
    {
        var now = DateTimeOffset.Now;
        var stats = new HashSet<string>();
        var quota = new HashSet<string>();
        var logs = new HashSet<string>();
        var logFilters = new List<NetworkFilter>();
        bool gStats = false, gQuota = false, gLogs = false;

        foreach (var r in rules)
        {
            if (r.Type != RuleType.Ignore || !r.Enabled) continue;
            if (!RuleScheduler.IsActive(r.Schedule, now)) continue;

            bool isFilter = r.ExecutablePath.StartsWith("filter:", StringComparison.OrdinalIgnoreCase);
            bool isGlobal = r.ExecutablePath.StartsWith("global:", StringComparison.OrdinalIgnoreCase);
            string key = LimitRule.NormalizePath(r.ExecutablePath);

            if (r.IgnoreScope.HasFlag(IgnoreScope.Stats)) { if (isGlobal) gStats = true; else if (!isFilter) stats.Add(key); }
            if (r.IgnoreScope.HasFlag(IgnoreScope.Quotas)) { if (isGlobal) gQuota = true; else if (!isFilter) quota.Add(key); }
            if (r.IgnoreScope.HasFlag(IgnoreScope.Logs))
            {
                if (isGlobal) gLogs = true;
                else if (isFilter)
                {
                    var f = _filtersCache.FirstOrDefault(x => x.Id == r.FilterId);
                    if (f is not null) logFilters.Add(f);
                }
                else logs.Add(key);
            }
        }

        _statsIgnore = stats; _quotaIgnore = quota; _logsIgnore = logs;
        _statsIgnoreGlobal = gStats; _quotaIgnoreGlobal = gQuota; _logsIgnoreGlobal = gLogs;
        _logsIgnoreFilters = logFilters;
    }

    private bool IsLogIgnored(string path, string remoteAddr, string remoteHost, int remotePort, int localPort, bool isTcp)
    {
        if (_logsIgnoreGlobal) return true;
        if (_logsIgnore.Contains(LimitRule.NormalizePath(path))) return true;
        if (_logsIgnoreFilters.Count > 0)
        {
            System.Net.IPAddress.TryParse(remoteAddr, out var ip);
            var ctx = new MatchContext(string.Empty, LimitRule.NormalizePath(path), ip, remotePort, localPort, isTcp, true, string.Empty, string.Empty, remoteHost);
            foreach (var f in _logsIgnoreFilters)
                if (FilterMatcher.Matches(f, ctx)) return true;
        }
        return false;
    }

    private void FlushStats()
    {
        if (_usageAccum.Count == 0) return;
        var rows = _usageAccum
            .Select(kv => (kv.Key, kv.Value.Name, kv.Value.Down, kv.Value.Up))
            .ToList();
        _usageAccum.Clear();
        _stats.FlushUsage(rows);
    }

    private void ProcessConnections(Dictionary<string, LimitRule> rulesByPath)
    {
        // Drain lifecycle events, enrich with process identity, classify by current rule.
        var events = new List<ConnectionEvent>();
        foreach (var (ts, isClose, conn) in _tracker.DrainEvents())
        {
            var (name, path) = _resolver.GetInfo(conn.Pid);
            if (IsLogIgnored(path, conn.RemoteAddress, conn.RemoteHost, conn.RemotePort, conn.LocalPort, conn.Protocol == ConnProtocol.Tcp))
                continue;
            rulesByPath.TryGetValue(LimitRule.NormalizePath(path), out var rule);

            if (!isClose)
            {
                bool isAskRule = rule is { Enabled: true } && rule.IsBlockRule && rule.BlockMode == BlockMode.Ask;
                if (isAskRule || (_askMode && (rule is null || !rule.Enabled)))
                {
                    conn.ProcessName = name;
                    conn.ExecutablePath = path;
                    _askBroker.Consider(conn, name);
                }
            }

            events.Add(new ConnectionEvent
            {
                TimestampUnix = ts,
                Type = isClose ? ConnEventType.Closed : Classify(rule),
                Pid = conn.Pid,
                ProcessName = name,
                ExecutablePath = path,
                Protocol = conn.Protocol,
                LocalPort = conn.LocalPort,
                RemoteAddress = conn.RemoteAddress,
                RemoteHost = conn.RemoteHost,
                RemotePort = conn.RemotePort,
                RuleName = isClose ? string.Empty : (rule?.Name ?? string.Empty)
            });
        }

        lock (_ruleEvtGate)
        {
            if (_pendingRuleEvents.Count > 0)
            {
                events.AddRange(_pendingRuleEvents);
                _pendingRuleEvents.Clear();
            }
        }

        if (events.Count > 0) _conn.InsertEvents(events);

        // Upsert the live connection table every ~5 ticks; sweep idle + evict old closed.
        if (++_connSnapTick >= 5)
        {
            _connSnapTick = 0;
            var snaps = _tracker.SnapshotConnections();
            var keep = new List<ConnectionInfo>(snaps.Count);
            foreach (var c in snaps)
            {
                var (name, path) = _resolver.GetInfo(c.Pid);
                c.ProcessName = name;
                c.ExecutablePath = path;
                if (IsLogIgnored(path, c.RemoteAddress, c.RemoteHost, c.RemotePort, c.LocalPort, c.Protocol == ConnProtocol.Tcp))
                    continue;
                keep.Add(c);
            }
            _conn.UpsertConnections(keep);
            _tracker.IdleSweep(90);
            _tracker.DropOldClosed(300);
        }

        // Retention cleanup every ~120 ticks (a couple of minutes).
        if (++_connCleanupTick >= 120)
        {
            _connCleanupTick = 0;
            var s = _store.LoadSettings();
            _conn.Cleanup(s.HistoryRetentionDays, 50000);
        }
    }

    private static ConnEventType Classify(LimitRule? rule)
    {
        if (rule is null || !rule.Enabled) return ConnEventType.Created;
        if (rule.IsBlockRule) return rule.BlockMode == BlockMode.Deny ? ConnEventType.Blocked : ConnEventType.Allowed;
        if (rule.DownloadLimitBytesPerSec > 0 || rule.UploadLimitBytesPerSec > 0) return ConnEventType.LimitApplied;
        return ConnEventType.Created;
    }

    private static string RuleSummary(LimitRule rule)
    {
        if (rule.IsBlockRule) return rule.BlockMode == BlockMode.Deny ? "Blocked" : "Allowed";
        if (rule.DownloadLimitBytesPerSec > 0 || rule.UploadLimitBytesPerSec > 0) return "Limit applied";
        return "No cap";
    }

    private void QueueRuleEvent(ConnEventType type, string path, string name, string detail)
    {
        string display = string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileName(path ?? string.Empty) : name;
        var ev = new ConnectionEvent
        {
            TimestampUnix = ConnStore.NowUnix(),
            Type = type,
            Pid = 0,
            ProcessName = display,
            ExecutablePath = path ?? string.Empty,
            RuleName = name ?? string.Empty,
            Detail = detail ?? string.Empty
        };
        lock (_ruleEvtGate) _pendingRuleEvents.Add(ev);
    }

    /// <summary>
    /// Synchronous IPC dispatch. Called from IpcServer worker tasks (local UI) and from the
    /// remote-admin / local-API HTTP servers. ZLimiter does NOT restrict local Windows users:
    /// any local caller may do anything. Remote and API callers are still authenticated by
    /// their own bearer tokens (and remote callers are additionally limited to the configured
    /// <see cref="RemoteAdminSettings.RemotePermissions"/>) before reaching this handler.
    /// </summary>
    private IpcResponse HandleRequest(IpcRequest request, CallerContext caller)
    {
        switch (request.Type)
        {
            case IpcRequestType.Ping:
                return IpcResponse.Ok();

            case IpcRequestType.WhoAmI:
                return new IpcResponse
                {
                    IsAdmin = caller.IsAdmin,
                    CurrentUser = caller.User
                };

            case IpcRequestType.GetSnapshot:
                lock (_snapshotGate)
                    return new IpcResponse { Snapshot = _latestSnapshot };

            case IpcRequestType.GetRules:
                return new IpcResponse { Rules = _store.LoadRules() };

            case IpcRequestType.SetRule:
                if (request.Rule is null)
                    return IpcResponse.Fail("SetRule called without a rule.");
                {
                    string setKey = LimitRule.NormalizePath(request.Rule.ExecutablePath);
                    if (setKey.Length == 0)
                    {
                        _logger.LogWarning("SetRule rejected: empty target path for rule '{Name}'.", request.Rule.Name);
                        return IpcResponse.Fail("This rule has no target application/path, so it cannot be saved.");
                    }
                    try
                    {
                        bool existed = _store.LoadRules()
                            .Any(r => LimitRule.NormalizePath(r.ExecutablePath) == setKey);
                        _store.UpsertRule(request.Rule);
                        // Always force the effective set to be recomputed and re-pushed to the
                        // engine next tick - even if the result is an empty set (e.g. the user just
                        // disabled their only rule). A plain signature compare would miss that.
                        _forceRulePush = true;
                        _logger.LogInformation(
                            "Rule {Action} ({State}): '{Name}' path='{Path}' type={Type} down={Down} up={Up} by {User}.",
                            existed ? "changed" : "created",
                            request.Rule.Enabled ? "ENABLED" : "DISABLED",
                            request.Rule.Name, setKey, request.Rule.Type,
                            request.Rule.DownloadLimitBytesPerSec, request.Rule.UploadLimitBytesPerSec,
                            caller.User);
                        QueueRuleEvent(existed ? ConnEventType.RuleChanged : ConnEventType.RuleApplied,
                            request.Rule.ExecutablePath, request.Rule.Name ?? request.Rule.DisplayName ?? string.Empty,
                            RuleSummary(request.Rule));
                        return IpcResponse.Ok();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SetRule failed to persist rule '{Name}' ({Path}).", request.Rule.Name, setKey);
                        return IpcResponse.Fail("Could not save the rule to disk: " + ex.Message);
                    }
                }

            case IpcRequestType.RemoveRule:
                if (string.IsNullOrWhiteSpace(request.ExecutablePath))
                    return IpcResponse.Fail("RemoveRule called without a path.");
                _store.RemoveRule(request.ExecutablePath);
                _forceRulePush = true; // drop it from enforcement next tick
                _logger.LogInformation("Rule removed: path='{Path}'.", LimitRule.NormalizePath(request.ExecutablePath));
                QueueRuleEvent(ConnEventType.RuleRemoved, request.ExecutablePath, string.Empty, "Rule removed");
                return IpcResponse.Ok();

            case IpcRequestType.ResetRules:
                _store.ResetRules();
                _forceRulePush = true; // force re-push (engine clears all enforcement) next tick
                _logger.LogInformation("All rules reset/cleared.");
                return IpcResponse.Ok();

            case IpcRequestType.GetEngineStatus:
                return new IpcResponse { Status = _engine.Status };

            case IpcRequestType.GetRemoteSettings:
            {
                var rs = _remoteStore.Load();
                var view = rs.Clone();
                view.TokenHash = rs.HasToken ? "set" : string.Empty; // never expose the real hash
                return new IpcResponse { RemoteSettings = view };
            }

            case IpcRequestType.SetRemoteSettings:
                if (request.Remote is null) return IpcResponse.Fail("No settings provided.");
                {
                    var current = _remoteStore.Load();
                    var incoming = request.Remote;
                    if (string.IsNullOrEmpty(incoming.TokenHash) || incoming.TokenHash == "set")
                        incoming.TokenHash = current.TokenHash; // UI never carries the real hash
                    _remoteStore.Save(incoming);
                    _remoteServer.ApplySettings(incoming);
                    return IpcResponse.Ok();
                }

            case IpcRequestType.GenerateRemoteToken:
                {
                    string token = TokenAuth.Generate();
                    var rs2 = _remoteStore.Load();
                    rs2.TokenHash = TokenAuth.Hash(token);
                    _remoteStore.Save(rs2);
                    _remoteServer.ApplySettings(rs2);
                    return new IpcResponse { Token = token };
                }

            case IpcRequestType.GetStatsSummary:
            {
                long from = StatsStore.HourDaysAgo(30);
                var totals = _stats.GetTotals(from);
                return new IpcResponse { Stats = new StatsSummary { TotalDown = totals.Down, TotalUp = totals.Up, TopApps = _stats.GetTopApps(from, 15) } };
            }

            case IpcRequestType.GetConnections:
                return new IpcResponse { Connections = _conn.GetConnections(null, null, request.Limit > 0 ? request.Limit : 500) };

            case IpcRequestType.GetConnectionEvents:
                return new IpcResponse { Events = _conn.GetEvents(null, null, null, request.Limit > 0 ? request.Limit : 500) };

            case IpcRequestType.GetLocalApiSettings:
            {
                var ls = _localApiStore.Load();
                var view = ls.Clone();
                view.TokenHash = ls.HasToken ? "set" : string.Empty;
                return new IpcResponse { LocalApiSettings = view };
            }

            case IpcRequestType.SetLocalApiSettings:
                if (request.LocalApi is null) return IpcResponse.Fail("No settings provided.");
                {
                    var current = _localApiStore.Load();
                    var incoming = request.LocalApi;
                    if (string.IsNullOrEmpty(incoming.TokenHash) || incoming.TokenHash == "set")
                        incoming.TokenHash = current.TokenHash;
                    _localApiStore.Save(incoming);
                    _localApiServer.ApplySettings(incoming);
                    return IpcResponse.Ok();
                }

            case IpcRequestType.GenerateLocalApiToken:
                {
                    string token = TokenAuth.Generate();
                    var current = _localApiStore.Load();
                    current.TokenHash = TokenAuth.Hash(token);
                    _localApiStore.Save(current);
                    _localApiServer.ApplySettings(current);
                    return new IpcResponse { Token = token };
                }

            case IpcRequestType.GetPendingAsk:
                return new IpcResponse { PendingAsks = _askBroker.GetPending() };

            case IpcRequestType.ResolveAsk:
                if (string.IsNullOrWhiteSpace(request.AskId)) return IpcResponse.Fail("No ask id provided.");
                _askBroker.Resolve(request.AskId, request.AskDecision);
                return IpcResponse.Ok();

            default:
                return IpcResponse.Fail($"Unknown request type {request.Type}.");
        }
    }

    /// <summary>
    /// Releases the WinDivert handle + ETW session promptly when the service is asked
    /// to stop, so the kernel unloads the driver and an installer/upgrade can replace
    /// WinDivert64.sys without an "access denied" lock.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { FlushStats(); } catch { /* ignore */ }
            try { FlushConnections(); } catch { /* ignore */ }
            try { _engine.Dispose(); } catch { /* already torn down */ }
            try { _monitor.Dispose(); } catch { /* already torn down */ }
            try { _stats.Dispose(); } catch { /* ignore */ }
            try { _conn.Dispose(); } catch { /* ignore */ }
            try { _remoteServer.Dispose(); } catch { /* ignore */ }
            try { _localApiServer.Dispose(); } catch { /* ignore */ }
        }
    }

    private void FlushConnections()
    {
        var snaps = _tracker.SnapshotConnections();
        foreach (var c in snaps)
        {
            var (name, path) = _resolver.GetInfo(c.Pid);
            c.ProcessName = name;
            c.ExecutablePath = path;
        }
        _conn.UpsertConnections(snaps);
    }

    public override void Dispose()
    {
        _engine.Dispose();
        _monitor.Dispose();
        _stats.Dispose();
        _conn.Dispose();
        _remoteServer.Dispose();
        _localApiServer.Dispose();
        base.Dispose();
    }
}

using System.Collections.Concurrent;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;

namespace ZLimiter.Service;

/// <summary>
/// Drives interactive Ask mode. When a new connection from an app with no clear allow/deny
/// rule appears (and Ask mode is on, or the app has an Ask rule), it becomes "pending" and
/// the engine temporarily blocks that app while the user decides. Decisions are remembered
/// for the session; "always" choices are saved as real rules. Pending prompts that aren't
/// answered within the timeout fall back to the configured default action. Every decision
/// is written to the connection log.
/// </summary>
public sealed class AskBroker
{
    private readonly ConcurrentDictionary<string, AskRequest> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _sessionAllow = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _sessionBlock = new(StringComparer.OrdinalIgnoreCase);

    private readonly Action<LimitRule> _createRule;
    private readonly Action<ConnectionEvent> _log;

    public AskBroker(Action<LimitRule> createRule, Action<ConnectionEvent> log)
    {
        _createRule = createRule;
        _log = log;
    }

    /// <summary>True if the app already has a session decision (so no new prompt is needed).</summary>
    public bool HasSessionDecision(string normalizedPath) =>
        _sessionAllow.ContainsKey(normalizedPath) || _sessionBlock.ContainsKey(normalizedPath);

    /// <summary>Considers a new connection for a prompt; no-op if it is not applicable or already known.</summary>
    public void Consider(ConnectionInfo conn, string displayName)
    {
        string path = LimitRule.NormalizePath(conn.ExecutablePath);
        if (path.Length == 0) return;
        if (_sessionAllow.ContainsKey(path) || _sessionBlock.ContainsKey(path) || _pending.ContainsKey(path)) return;

        _pending[path] = new AskRequest
        {
            Id = path,
            Pid = conn.Pid,
            ProcessName = conn.ProcessName,
            ExecutablePath = conn.ExecutablePath,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? conn.ProcessName : displayName,
            RemoteAddress = conn.RemoteAddress,
            RemoteHost = conn.RemoteHost,
            RemotePort = conn.RemotePort,
            IsTcp = conn.Protocol == ConnProtocol.Tcp,
            CreatedUnix = ConnStore.NowUnix()
        };
    }

    public List<AskRequest> GetPending() => _pending.Values.OrderBy(r => r.CreatedUnix).ToList();

    /// <summary>Apps to temporarily block: those awaiting a decision plus session "block" choices.</summary>
    public HashSet<string> BlockedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in _pending.Keys) set.Add(k);
        foreach (var k in _sessionBlock.Keys) set.Add(k);
        return set;
    }

    public void Resolve(string askId, AskDecision decision)
    {
        string path = LimitRule.NormalizePath(askId ?? string.Empty);
        if (!_pending.TryRemove(path, out var req)) return;

        switch (decision)
        {
            case AskDecision.AllowOnce:
                _sessionAllow[path] = 0;
                LogDecision(req, ConnEventType.Allowed, "Allowed once (Ask)");
                break;
            case AskDecision.BlockOnce:
                _sessionBlock[path] = 0;
                LogDecision(req, ConnEventType.Blocked, "Blocked once (Ask)");
                break;
            case AskDecision.AlwaysAllow:
                _sessionAllow[path] = 0;
                _createRule(MakeRule(req, block: false));
                LogDecision(req, ConnEventType.RuleApplied, "Always allow (Ask)");
                break;
            case AskDecision.AlwaysBlock:
                _sessionBlock[path] = 0;
                _createRule(MakeRule(req, block: true));
                LogDecision(req, ConnEventType.RuleApplied, "Always block (Ask)");
                break;
        }
    }

    public void Timeout(int seconds, bool defaultAllow)
    {
        if (_pending.IsEmpty) return;
        long cutoff = ConnStore.NowUnix() - Math.Max(3, seconds);
        foreach (var kv in _pending)
        {
            if (kv.Value.CreatedUnix > cutoff) continue;
            if (!_pending.TryRemove(kv.Key, out var req)) continue;
            if (defaultAllow)
            {
                _sessionAllow[kv.Key] = 0;
                LogDecision(req, ConnEventType.Allowed, "Allowed (Ask timeout default)");
            }
            else
            {
                _sessionBlock[kv.Key] = 0;
                LogDecision(req, ConnEventType.Blocked, "Blocked (Ask timeout default)");
            }
        }
    }

    private static LimitRule MakeRule(AskRequest req, bool block) => new()
    {
        ExecutablePath = req.ExecutablePath,
        DisplayName = req.DisplayName,
        Name = string.IsNullOrWhiteSpace(req.DisplayName) ? req.ProcessName : req.DisplayName,
        Type = RuleType.Block,
        UseTrafficShaping = false,
        BlockMode = block ? BlockMode.Deny : BlockMode.Allow,
        Enabled = true,
        CreatedUtc = DateTime.UtcNow,
        ModifiedUtc = DateTime.UtcNow
    };

    private void LogDecision(AskRequest req, ConnEventType type, string detail) =>
        _log(new ConnectionEvent
        {
            TimestampUnix = ConnStore.NowUnix(),
            Type = type,
            Pid = req.Pid,
            ProcessName = req.ProcessName,
            ExecutablePath = req.ExecutablePath,
            Protocol = req.IsTcp ? ConnProtocol.Tcp : ConnProtocol.Udp,
            RemoteAddress = req.RemoteAddress,
            RemoteHost = req.RemoteHost,
            RemotePort = req.RemotePort,
            RuleName = "Ask",
            Detail = detail
        });
}

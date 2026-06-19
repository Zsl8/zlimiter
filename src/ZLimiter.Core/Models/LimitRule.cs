namespace ZLimiter.Core.Models;

/// <summary>What a rule does. Limit and Block are enforced today; the others are
/// reserved for later phases (their UI/storage land first, enforcement follows).</summary>
public enum RuleType
{
    Limit,
    Block,
    Quota,
    Priority,
    Ignore
}

/// <summary>Firewall-style decision for a Block rule.</summary>
public enum BlockMode
{
    /// <summary>Drop the app's traffic (no internet).</summary>
    Deny,
    /// <summary>Explicitly allow (no limiting). Pass-through.</summary>
    Allow,
    /// <summary>Prompt the user (placeholder: treated as pass-through until the
    /// interactive prompt ships).</summary>
    Ask
}

/// <summary>What an Ignore rule exempts its target from. Combinable.</summary>
[Flags]
public enum IgnoreScope
{
    None = 0,
    /// <summary>Don't count the target's traffic in statistics.</summary>
    Stats = 1,
    /// <summary>Don't apply limit or block rules to the target (pass-through).</summary>
    Enforcement = 2,
    /// <summary>Don't count the target toward quota rules.</summary>
    Quotas = 4,
    /// <summary>Don't record the target in the connection log / history.</summary>
    Logs = 8
}

/// <summary>
/// A persistent rule. Keyed by the target executable path so it survives restarts and
/// applies to every instance of that program. 0 on a limit field = no cap that way.
///
/// Backward compatible: older rules only had <see cref="UseTrafficShaping"/>; the engine
/// still treats <c>UseTrafficShaping == false</c> as a Deny block, and new rules also set
/// <see cref="Type"/> + <see cref="BlockMode"/> explicitly.
/// </summary>
public sealed class LimitRule
{
    /// <summary>
    /// Normalized (lowercase) full path of the target executable. This is the match key.
    /// </summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Friendly name shown in the Rules list (defaults to the process name).</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Optional user nickname. Display only - matching always uses the path.</summary>
    public string Nickname { get; set; } = string.Empty;

    /// <summary>Optional rule name (defaults to the app name).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional free-text notes.</summary>
    public string Notes { get; set; } = string.Empty;

    /// <summary>Manual ordering / priority hint (lower = earlier). Reserved for priority work.</summary>
    public int Order { get; set; }

    /// <summary>What this rule does.</summary>
    public RuleType Type { get; set; } = RuleType.Limit;

    /// <summary>For Block rules: Allow / Deny / Ask.</summary>
    public BlockMode BlockMode { get; set; } = BlockMode.Deny;

    /// <summary>Download cap in bytes/second. 0 = no download cap.</summary>
    public long DownloadLimitBytesPerSec { get; set; }

    /// <summary>Upload cap in bytes/second. 0 = no upload cap.</summary>
    public long UploadLimitBytesPerSec { get; set; }

    /// <summary>Master on/off. When false the rule is kept but not enforced.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>When true the app is explicitly unlimited regardless of caps.</summary>
    public bool Unlimited { get; set; }

    /// <summary>Legacy flag: true = shape (limit), false = block. Kept for migration;
    /// new rules also set <see cref="Type"/>.</summary>
    public bool UseTrafficShaping { get; set; } = true;

    /// <summary>Optional id of a saved <see cref="NetworkFilter"/> that scopes this rule to
    /// matching traffic (IP/port/protocol/domain/direction). Null/empty = whole-app rule.</summary>
    public string? FilterId { get; set; }

    /// <summary>Optional time-based schedule. When its Enabled flag is set, the rule is only
    /// enforced inside the schedule window (evaluated by the background service).</summary>
    public RuleSchedule? Schedule { get; set; }

    /// <summary>Quota cap in bytes for a Quota rule (0 = unset). Counted over the period.</summary>
    public long QuotaBytes { get; set; }

    /// <summary>Quota period length in days (1 = daily, 7 = weekly, 30 = monthly).</summary>
    public int QuotaPeriodDays { get; set; } = 1;

    /// <summary>For an Ignore rule: what its target is exempt from. Defaults to Enforcement
    /// (the original Ignore behavior) so older rules keep working.</summary>
    public IgnoreScope IgnoreScope { get; set; } = IgnoreScope.Enforcement;

    /// <summary>When the rule was first created (UTC).</summary>
    public DateTime CreatedUtc { get; set; }

    /// <summary>When the rule was last modified (UTC).</summary>
    public DateTime ModifiedUtc { get; set; }

    /// <summary>True if this rule blocks (drops) traffic, accounting for legacy rules.</summary>
    public bool IsBlockRule => Type == RuleType.Block || !UseTrafficShaping;

    /// <summary>True if this rule actually drops packets (a Deny block).</summary>
    public bool IsEnforcedDeny => IsBlockRule && BlockMode == BlockMode.Deny;

    public LimitRule Clone()
    {
        var c = (LimitRule)MemberwiseClone();
        if (Schedule is not null) c.Schedule = Schedule.Clone();
        return c;
    }

    /// <summary>Normalizes a path to the canonical key form used for matching.</summary>
    public static string NormalizePath(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().ToLowerInvariant();
}

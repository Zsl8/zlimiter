namespace ZLimiter.Core.Models;

/// <summary>
/// Optional time-based schedule for a rule. When <see cref="Enabled"/> is true the rule is
/// only enforced inside the window (time of day + days of week + optional date range);
/// outside the window it is paused automatically. Evaluated by the background service via
/// <c>RuleScheduler</c>, so schedules work even with the UI closed.
/// </summary>
public sealed class RuleSchedule
{
    /// <summary>Master switch for the schedule. False = the rule follows its own Enabled flag always.</summary>
    public bool Enabled { get; set; }

    /// <summary>Local start time, "HH:mm" (e.g. "18:00").</summary>
    public string StartTime { get; set; } = "18:00";

    /// <summary>Local end time, "HH:mm". If &lt;= start, the window wraps past midnight.</summary>
    public string EndTime { get; set; } = "23:00";

    /// <summary>Days the window applies to: 0=Sunday .. 6=Saturday. Empty = every day.</summary>
    public List<int> DaysOfWeek { get; set; } = new();

    /// <summary>Optional inclusive start date "yyyy-MM-dd" (empty = no lower bound).</summary>
    public string StartDate { get; set; } = string.Empty;

    /// <summary>Optional inclusive end date "yyyy-MM-dd" (empty = no upper bound).</summary>
    public string EndDate { get; set; } = string.Empty;

    public RuleSchedule Clone()
    {
        var c = (RuleSchedule)MemberwiseClone();
        c.DaysOfWeek = new List<int>(DaysOfWeek);
        return c;
    }
}

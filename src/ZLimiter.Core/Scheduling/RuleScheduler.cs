using System.Globalization;
using ZLimiter.Core.Models;

namespace ZLimiter.Core.Scheduling;

/// <summary>
/// Evaluates rule schedules. Pure and side-effect free so both the service (enforcement)
/// and the UI (indicators / next-transition text) share identical logic.
/// </summary>
public static class RuleScheduler
{
    /// <summary>Is the rule enforced at <paramref name="now"/>? No/disabled schedule = always.</summary>
    public static bool IsActive(RuleSchedule? s, DateTimeOffset now)
    {
        if (s is null || !s.Enabled) return true;

        if (TryDate(s.StartDate, out var sd) && now.Date < sd) return false;
        if (TryDate(s.EndDate, out var ed) && now.Date > ed) return false;

        if (!TryTime(s.StartTime, out var start) || !TryTime(s.EndTime, out var end))
            return true; // malformed time window -> treat as no time restriction

        TimeSpan t = now.TimeOfDay;
        int dow = (int)now.DayOfWeek;           // 0=Sunday .. 6=Saturday
        bool overnight = end <= start;

        bool inTime;
        int windowDay = dow;
        if (!overnight)
        {
            inTime = t >= start && t < end;
        }
        else if (t >= start)
        {
            inTime = true;                      // evening side of an overnight window
        }
        else if (t < end)
        {
            inTime = true;
            windowDay = (dow + 6) % 7;          // morning side belongs to the previous day's window
        }
        else
        {
            inTime = false;
        }

        if (!inTime) return false;
        if (s.DaysOfWeek.Count > 0 && !s.DaysOfWeek.Contains(windowDay)) return false;
        return true;
    }

    /// <summary>
    /// Next time the rule's active state flips, scanning up to 8 days ahead. Returns null if
    /// there's no schedule or no change within that window. BecomesActive = the state after.
    /// </summary>
    public static (DateTimeOffset Time, bool BecomesActive)? NextTransition(RuleSchedule? s, DateTimeOffset now)
    {
        if (s is null || !s.Enabled) return null;

        bool current = IsActive(s, now);
        var probe = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset);
        for (int i = 0; i < 8 * 24 * 60; i++)
        {
            probe = probe.AddMinutes(1);
            bool a = IsActive(s, probe);
            if (a != current) return (probe, a);
        }
        return null;
    }

    private static bool TryTime(string text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out time);
    }

    private static bool TryDate(string text, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return DateTime.TryParseExact(text.Trim(), new[] { "yyyy-MM-dd", "yyyy-M-d" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}

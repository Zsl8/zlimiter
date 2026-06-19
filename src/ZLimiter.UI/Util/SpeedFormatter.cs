using System.Globalization;
using ZLimiter.Core.Models;

namespace ZLimiter.UI.Util;

/// <summary>
/// Human-readable formatting for byte rates and totals. Rates honor the user's
/// chosen unit system (bytes/sec vs bits/sec); totals are always shown as a data
/// amount (B/KB/MB/GB). All math goes through bytes/second as the single base unit.
/// </summary>
public static class SpeedFormatter
{
    private const double KB = 1024d;
    private const double MB = 1024d * 1024d;
    private const double GB = 1024d * 1024d * 1024d;

    /// <summary>Formats a bytes/sec rate using the current global unit preference.</summary>
    public static string Rate(long bytesPerSec) => RateIn(bytesPerSec, UnitPreferences.System);

    /// <summary>Formats a bytes/sec rate in a specific unit system.</summary>
    public static string RateIn(long bytesPerSec, SpeedUnitSystem system)
    {
        if (bytesPerSec <= 0) return "0";
        var unit = SpeedUnits.BestDisplayUnit(bytesPerSec, system);
        return Format(bytesPerSec / unit.BytesPerUnit) + " " + unit.Label;
    }

    /// <summary>Formats a total data amount (always bytes-based).</summary>
    public static string Size(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < KB) return $"{bytes} B";
        if (bytes < MB) return Format(bytes / KB) + " KB";
        if (bytes < GB) return Format(bytes / MB) + " MB";
        return Format(bytes / GB) + " GB";
    }

    /// <summary>Converts a value entered in a unit to the bytes/sec base (for storage).</summary>
    public static long ToBytesPerSec(double value, SpeedUnit unit) =>
        (long)Math.Round(Math.Max(0, value) * unit.BytesPerUnit);

    /// <summary>Converts a stored bytes/sec value into a given unit (for display/edit).</summary>
    public static double FromBytesPerSec(long bytesPerSec, SpeedUnit unit) =>
        unit.BytesPerUnit <= 0 ? 0 : bytesPerSec / unit.BytesPerUnit;

    private static string Format(double value)
    {
        // 2 decimals under 100, whole numbers above; trim trailing zeros.
        string s = value >= 100
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
        return s;
    }
}

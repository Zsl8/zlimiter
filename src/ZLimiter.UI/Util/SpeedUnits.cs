using ZLimiter.Core.Models;

namespace ZLimiter.UI.Util;

/// <summary>
/// One selectable speed unit (e.g. "MB/s" or "Mbps") and how many bytes/second it
/// represents. Storage is always bytes/second; units only convert for display/input.
/// </summary>
public sealed class SpeedUnit
{
    public string Label { get; }
    public double BytesPerUnit { get; }      // value-in-this-unit * BytesPerUnit = bytes/sec
    public SpeedUnitSystem System { get; }

    public SpeedUnit(string label, double bytesPerUnit, SpeedUnitSystem system)
    {
        Label = label;
        BytesPerUnit = bytesPerUnit;
        System = system;
    }

    public override string ToString() => Label;
}

/// <summary>The catalog of units for each system plus selection/conversion helpers.</summary>
public static class SpeedUnits
{
    private const double B  = 1d;
    private const double KB = 1024d;
    private const double MB = 1024d * 1024d;
    private const double GB = 1024d * 1024d * 1024d;

    // Bits: decimal SI, and 1 byte = 8 bits  => bytes/sec = bits/sec / 8.
    private const double Bit  = 1d / 8d;            // 0.125 B/s
    private const double Kbit = 1000d / 8d;         // 125
    private const double Mbit = 1_000_000d / 8d;    // 125000
    private const double Gbit = 1_000_000_000d / 8d;

    public static readonly SpeedUnit[] ByteUnits =
    {
        new("B/s",  B,  SpeedUnitSystem.Bytes),
        new("KB/s", KB, SpeedUnitSystem.Bytes),
        new("MB/s", MB, SpeedUnitSystem.Bytes),
        new("GB/s", GB, SpeedUnitSystem.Bytes),
    };

    public static readonly SpeedUnit[] BitUnits =
    {
        new("bps",  Bit,  SpeedUnitSystem.Bits),
        new("Kbps", Kbit, SpeedUnitSystem.Bits),
        new("Mbps", Mbit, SpeedUnitSystem.Bits),
        new("Gbps", Gbit, SpeedUnitSystem.Bits),
    };

    public static SpeedUnit[] For(SpeedUnitSystem system) =>
        system == SpeedUnitSystem.Bits ? BitUnits : ByteUnits;

    /// <summary>A sensible default edit unit (KB/s or Kbps).</summary>
    public static SpeedUnit DefaultEditUnit(SpeedUnitSystem system) =>
        system == SpeedUnitSystem.Bits ? BitUnits[1] : ByteUnits[1];

    /// <summary>Largest unit in which the value reads as &gt;= 1 (for clean display).</summary>
    public static SpeedUnit BestDisplayUnit(long bytesPerSec, SpeedUnitSystem system)
    {
        var units = For(system);
        for (int i = units.Length - 1; i >= 1; i--)
            if (bytesPerSec >= units[i].BytesPerUnit) return units[i];
        return units[0];
    }

    /// <summary>Finds the matching unit object in a system by label, else the default.</summary>
    public static SpeedUnit FromLabel(string? label, SpeedUnitSystem system)
    {
        foreach (var u in For(system))
            if (string.Equals(u.Label, label, StringComparison.OrdinalIgnoreCase))
                return u;
        return DefaultEditUnit(system);
    }
}

/// <summary>
/// App-wide speed display preference. The current system is read by the formatter and
/// by every view model; <see cref="Changed"/> lets the UI refresh when the user flips it.
/// </summary>
public static class UnitPreferences
{
    public static SpeedUnitSystem System { get; private set; } = SpeedUnitSystem.Bytes;

    /// <summary>Raised when the preferred unit system changes.</summary>
    public static event Action? Changed;

    /// <summary>Sets the preference at startup without notifying (no listeners yet).</summary>
    public static void Initialize(SpeedUnitSystem system) => System = system;

    /// <summary>Changes the preference and notifies the UI to re-render.</summary>
    public static void SetSystem(SpeedUnitSystem system)
    {
        if (System == system) return;
        System = system;
        Changed?.Invoke();
    }
}

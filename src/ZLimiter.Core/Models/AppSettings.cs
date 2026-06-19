namespace ZLimiter.Core.Models;

public enum AppTheme
{
    Dark,
    Light
}

/// <summary>
/// How speeds are shown to the user. Storage is ALWAYS bytes/second; this only
/// affects display and input. Bytes = B/s..GB/s (binary, 1 KB/s = 1024 B/s).
/// Bits = bps..Gbps (decimal, 1 Kbps = 1000 bps; 1 byte = 8 bits).
/// </summary>
public enum SpeedUnitSystem
{
    Bytes,
    Bits
}

/// <summary>
/// User preferences. Persisted alongside the rules in ProgramData so both the UI
/// and the Service can read them.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Launch the UI automatically at logon (HKCU Run key).</summary>
    public bool StartWithWindows { get; set; }

    /// <summary>Hide to the system tray instead of closing when the window is closed.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Start the window already hidden in the tray.</summary>
    public bool StartMinimized { get; set; }

    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>Preferred speed display: bytes/second (default) or bits/second.</summary>
    public SpeedUnitSystem SpeedUnitSystem { get; set; } = SpeedUnitSystem.Bytes;

    /// <summary>How often (ms) the Service samples and pushes stats to the UI.</summary>
    public int SamplingIntervalMs { get; set; } = 1000;

    /// <summary>Days of connection history / log to keep before automatic cleanup.</summary>
    public int HistoryRetentionDays { get; set; } = 30;

    /// <summary>Opt-in VirusTotal lookups (hash only). Off by default.</summary>
    public bool VirusTotalEnabled { get; set; }

    /// <summary>The user's own VirusTotal API key (required for lookups).</summary>
    public string VirusTotalApiKey { get; set; } = string.Empty;

    /// <summary>Global hotkey bindings: action name -&gt; gesture string (e.g. "Ctrl+Alt+L").</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();

    /// <summary>Opt-in GeoIP location lookups for remote IPs (cached). Off by default.</summary>
    public bool GeoIpEnabled { get; set; }

    /// <summary>Interactive Ask mode: prompt before a new, unruled app connects. Off by default.</summary>
    public bool AskModeEnabled { get; set; }

    /// <summary>Seconds to wait for an Ask decision before applying the default action.</summary>
    public int AskTimeoutSeconds { get; set; } = 20;

    /// <summary>Default action when an Ask prompt times out: true = allow, false = deny (default).</summary>
    public bool AskDefaultAllow { get; set; }

    public AppSettings Clone()
    {
        var c = (AppSettings)MemberwiseClone();
        c.Hotkeys = new Dictionary<string, string>(Hotkeys);
        return c;
    }
}

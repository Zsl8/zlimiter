using System.Text.Json.Serialization;

namespace ZLimiter.Core.Models;

/// <summary>
/// A snapshot of one process's network activity, sent from the Service to the UI
/// over IPC. Immutable-ish DTO: the Service rebuilds these each sampling tick.
/// </summary>
public sealed class ProcessNetInfo
{
    /// <summary>OS process id. Can be reused after a process exits, so never persist by PID alone.</summary>
    public int Pid { get; set; }

    /// <summary>Short process name, e.g. "chrome".</summary>
    public string ProcessName { get; set; } = string.Empty;

    /// <summary>Services hosted by this process (e.g. for svchost.exe), comma-separated. Empty if none.</summary>
    public string ServiceNames { get; set; } = string.Empty;

    /// <summary>UWP/Store package family name if this is a Store app. Empty otherwise.</summary>
    public string PackageName { get; set; } = string.Empty;

    /// <summary>Best-effort identity hint: "Store app", "Service host", or empty.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Full executable path, e.g. "C:\Program Files\Google\Chrome\chrome.exe".
    /// May be empty if the process exited or access was denied. This is the stable
    /// key used to persist rules across restarts.
    /// </summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Current download rate in bytes/second (averaged over the last sampling window).</summary>
    public long DownloadBytesPerSec { get; set; }

    /// <summary>Current upload rate in bytes/second.</summary>
    public long UploadBytesPerSec { get; set; }

    /// <summary>Total bytes downloaded by this process since the Service started monitoring it.</summary>
    public long TotalDownloaded { get; set; }

    /// <summary>Total bytes uploaded by this process since the Service started monitoring it.</summary>
    public long TotalUploaded { get; set; }

    /// <summary>True if the process moved any bytes during the last sampling window.</summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// The rule currently being enforced for this process, if any. Null = unlimited.
    /// Echoed back so the UI can render the current state without a second lookup.
    /// </summary>
    public LimitRule? ActiveRule { get; set; }

    [JsonIgnore]
    public bool HasLimit => ActiveRule is { Enabled: true, Unlimited: false };
}

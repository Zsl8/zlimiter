namespace ZLimiter.Core.Models;

/// <summary>A pending Ask-mode decision for a new connection awaiting the user's choice.</summary>
public sealed class AskRequest
{
    /// <summary>Stable id for this prompt (normalized executable path).</summary>
    public string Id { get; set; } = string.Empty;
    public int Pid { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string RemoteAddress { get; set; } = string.Empty;
    public string RemoteHost { get; set; } = string.Empty;
    public int RemotePort { get; set; }
    public bool IsTcp { get; set; }
    public long CreatedUnix { get; set; }
}

/// <summary>What the user chose for an Ask prompt.</summary>
public enum AskDecision
{
    AllowOnce,
    BlockOnce,
    AlwaysAllow,
    AlwaysBlock
}

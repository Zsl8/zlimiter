using System.IO;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;

namespace ZLimiter.Core.Ipc;

/// <summary>
/// Well-known constants for the UI &lt;-&gt; Service channel.
/// </summary>
public static class IpcConstants
{
    /// <summary>Named pipe both sides use. Local machine only — never exposed on the network.</summary>
    public const string PipeName = "ZLimiter.Engine.v1";

    /// <summary>Directory under ProgramData where rules.json / settings.json live.</summary>
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZLimiter");

    /// <summary>The Windows Service name used when installed via sc.exe.</summary>
    public const string ServiceName = "ZLimiterService";
}

public enum IpcRequestType
{
    /// <summary>Liveness/handshake check.</summary>
    Ping,
    /// <summary>Pull the latest per-process stats snapshot.</summary>
    GetSnapshot,
    /// <summary>Create or replace a rule (matched by ExecutablePath).</summary>
    SetRule,
    /// <summary>Remove a rule for a given ExecutablePath.</summary>
    RemoveRule,
    /// <summary>Return all persisted rules.</summary>
    GetRules,
    /// <summary>Delete every rule.</summary>
    ResetRules,
    /// <summary>Report whether the WinDivert shaping backend loaded successfully.</summary>
    GetEngineStatus,
    /// <summary>Return the caller's identity (display only; the app no longer restricts local users).</summary>
    WhoAmI,
    /// <summary>Return remote-administration settings (token hash omitted).</summary>
    GetRemoteSettings,
    /// <summary>Replace remote-administration settings (admin only).</summary>
    SetRemoteSettings,
    /// <summary>Generate a new remote token, store its hash, and return the raw token once (admin only).</summary>
    GenerateRemoteToken,
    /// <summary>Totals + top apps from local statistics.</summary>
    GetStatsSummary,
    /// <summary>Recent connection history records.</summary>
    GetConnections,
    /// <summary>Recent connection log events.</summary>
    GetConnectionEvents,
    /// <summary>Return local-API settings (token hash omitted).</summary>
    GetLocalApiSettings,
    /// <summary>Replace local-API settings (admin only).</summary>
    SetLocalApiSettings,
    /// <summary>Generate a new local-API token (admin only).</summary>
    GenerateLocalApiToken,
    /// <summary>Return connections awaiting an Ask-mode decision.</summary>
    GetPendingAsk,
    /// <summary>Submit the user's decision for an Ask prompt.</summary>
    ResolveAsk
}

/// <summary>One request from UI to Service. Exactly one payload field is used per type.</summary>
public sealed class IpcRequest
{
    public IpcRequestType Type { get; set; }

    /// <summary>Used by SetRule.</summary>
    public LimitRule? Rule { get; set; }

    /// <summary>Used by RemoveRule.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Used by SetRemoteSettings.</summary>
    public RemoteAdminSettings? Remote { get; set; }

    /// <summary>Used by SetLocalApiSettings.</summary>
    public LocalApiSettings? LocalApi { get; set; }

    /// <summary>Optional row limit for list endpoints (default applied by the service).</summary>
    public int Limit { get; set; }

    /// <summary>Used by ResolveAsk: which pending prompt.</summary>
    public string? AskId { get; set; }

    /// <summary>Used by ResolveAsk: the user's choice.</summary>
    public AskDecision AskDecision { get; set; }
}

/// <summary>One response from Service to UI.</summary>
public sealed class IpcResponse
{
    public bool Success { get; set; } = true;
    public string? Error { get; set; }

    /// <summary>Populated for GetSnapshot.</summary>
    public List<ProcessNetInfo>? Snapshot { get; set; }

    /// <summary>Populated for GetRules.</summary>
    public List<LimitRule>? Rules { get; set; }

    /// <summary>Populated for GetEngineStatus.</summary>
    public EngineStatus? Status { get; set; }

    /// <summary>Populated for GetRemoteSettings (token hash blanked for display).</summary>
    public RemoteAdminSettings? RemoteSettings { get; set; }

    /// <summary>Populated once for GenerateRemoteToken (the raw token, shown to the user once).</summary>
    public string? Token { get; set; }

    /// <summary>Caller identity for WhoAmI (display only - the app does not gate local users).</summary>
    public bool IsAdmin { get; set; }
    public string? CurrentUser { get; set; }

    /// <summary>Populated for GetStatsSummary.</summary>
    public StatsSummary? Stats { get; set; }

    /// <summary>Populated for GetConnections.</summary>
    public List<ConnectionInfo>? Connections { get; set; }

    /// <summary>Populated for GetConnectionEvents.</summary>
    public List<ConnectionEvent>? Events { get; set; }

    /// <summary>Populated for GetLocalApiSettings.</summary>
    public LocalApiSettings? LocalApiSettings { get; set; }

    /// <summary>Populated for GetPendingAsk.</summary>
    public List<AskRequest>? PendingAsks { get; set; }

    public static IpcResponse Ok() => new() { Success = true };
    public static IpcResponse Fail(string message) => new() { Success = false, Error = message };
}

/// <summary>Describes the health of the limiting backend so the UI can warn the user.</summary>
public sealed class EngineStatus
{
    /// <summary>True if WinDivert.dll + driver loaded and real shaping is available.</summary>
    public bool ShapingAvailable { get; set; }

    /// <summary>True if user-mode WFP block fallback is available.</summary>
    public bool BlockingAvailable { get; set; }

    /// <summary>True if the ETW monitor session started successfully.</summary>
    public bool MonitoringAvailable { get; set; }

    /// <summary>Human-readable detail (e.g. "WinDivert.dll not found" or "Running as SYSTEM").</summary>
    public string Detail { get; set; } = string.Empty;

    public string ServiceVersion { get; set; } = "1.0.0";
}

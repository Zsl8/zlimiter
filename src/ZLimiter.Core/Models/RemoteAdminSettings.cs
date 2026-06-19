namespace ZLimiter.Core.Models;

/// <summary>
/// Remote administration configuration. Disabled by default and never opens a port until
/// the user explicitly enables it AND sets a token. Binds to loopback by default so an
/// enabled-but-unconfigured server is not reachable from the network. The raw token is
/// never stored - only its SHA-256 hash.
/// </summary>
public sealed class RemoteAdminSettings
{
    /// <summary>Master switch. False by default - no listener is created.</summary>
    public bool Enabled { get; set; }

    /// <summary>Interface to bind. Loopback by default; the user must opt in to LAN exposure.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 48700;

    /// <summary>SHA-256 hex of the access token. Empty = no token set (server stays closed).</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Capabilities a token-authenticated remote operator is granted.</summary>
    public List<PermissionKind> RemotePermissions { get; set; } = new()
    {
        PermissionKind.ViewTraffic,
        PermissionKind.ViewStats,
        PermissionKind.EditRules,
        PermissionKind.ToggleLimits
    };

    public bool HasToken => !string.IsNullOrEmpty(TokenHash);

    /// <summary>The server only listens when explicitly enabled and a token exists.</summary>
    public bool ShouldListen => Enabled && HasToken;

    public RemoteAdminSettings Clone()
    {
        var c = (RemoteAdminSettings)MemberwiseClone();
        c.RemotePermissions = new List<PermissionKind>(RemotePermissions);
        return c;
    }
}

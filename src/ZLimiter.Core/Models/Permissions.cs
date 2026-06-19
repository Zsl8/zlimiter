namespace ZLimiter.Core.Models;

/// <summary>
/// Capabilities a token-authenticated REMOTE operator can be granted. ZLimiter no longer
/// restricts local Windows users - anyone who can open the app can change anything. This
/// enum survives only to scope what a remote-administration token is allowed to do
/// (see <see cref="RemoteAdminSettings.RemotePermissions"/>); it is not used to gate the
/// local UI.
/// </summary>
public enum PermissionKind
{
    ViewTraffic,
    ViewStats,
    EditRules,
    ToggleLimits,
    ChangeSettings,
    EnableRemote,
    UseApi,
    StopService
}

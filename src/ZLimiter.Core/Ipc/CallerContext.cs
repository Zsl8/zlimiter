namespace ZLimiter.Core.Ipc;

/// <summary>
/// Identity of an IPC or remote caller, used for permission decisions. Defaults are
/// fail-closed: an unidentified caller is treated as a non-admin with no name.
/// </summary>
public readonly record struct CallerContext(bool IsAdmin, string User, bool IsRemote)
{
    public static CallerContext Unknown => new(false, string.Empty, false);
}

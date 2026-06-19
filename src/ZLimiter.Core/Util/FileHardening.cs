using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ZLimiter.Core.Util;

/// <summary>
/// Best-effort filesystem hardening for files that hold secrets (the remote-admin and
/// developer-API token hashes). Restricts write access to SYSTEM + Administrators and
/// gives normal Users read-only. This protects the stored token hashes; it is NOT a local
/// user-permission system (ZLimiter no longer restricts what local users can do in the app).
/// </summary>
public static class FileHardening
{
    public static void HardenAcl(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read, AccessControlType.Allow));
            fi.SetAccessControl(sec);
        }
        catch
        {
            // Non-admin writer or a filesystem without ACLs; the token hash itself is the
            // primary protection, so this is a best-effort hardening only.
        }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ZLimiter.Core.Ipc;

namespace ZLimiter.UI.Services;

/// <summary>
/// Finds and starts the privileged engine. The UI itself stays a normal-user
/// process; this triggers a single UAC prompt to bring the engine up elevated.
/// Two paths are supported: an installed Windows Service (preferred) or launching
/// ZLimiter.Service.exe directly with elevation (dev / portable use).
/// </summary>
public static class ServiceLauncher
{
    /// <summary>Looks for ZLimiter.Service.exe next to the UI, then in a sibling folder.</summary>
    public static string? FindServiceExe()
    {
        string baseDir = AppContext.BaseDirectory;

        string[] candidates =
        {
            Path.Combine(baseDir, "ZLimiter.Service.exe"),
            Path.Combine(baseDir, "Service", "ZLimiter.Service.exe"),
            Path.Combine(Directory.GetParent(baseDir)?.FullName ?? baseDir, "ZLimiter.Service", "ZLimiter.Service.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Starts the engine elevated. Tries the installed Windows Service first; if that
    /// isn't present, launches the service executable with a UAC prompt.
    /// Returns (success, message-for-user). A declined UAC prompt returns false.
    /// </summary>
    public static (bool Ok, string Message) StartElevated()
    {
        // 1) Try the installed Windows Service.
        if (TryStartWindowsService(out string svcMsg))
            return (true, svcMsg);

        // 2) Fall back to launching the executable elevated.
        string? exe = FindServiceExe();
        if (exe is null)
            return (false, "ZLimiter.Service.exe was not found next to the app. " +
                           "Build the solution and copy the service output beside the UI, or install the Windows service.");

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas" // triggers UAC
            };
            Process.Start(psi);
            return (true, "Engine starting (elevated console). Grant the UAC prompt if shown.");
        }
        catch (Win32Exception)
        {
            // User clicked "No" on the UAC dialog.
            return (false, "Elevation was declined. The engine needs admin rights to monitor and limit traffic.");
        }
        catch (Exception ex)
        {
            return (false, "Could not start the engine: " + ex.Message);
        }
    }

    private static bool TryStartWindowsService(out string message)
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(IpcConstants.ServiceName);
            // Throws if the service isn't installed.
            var _ = sc.Status;

            if (sc.Status is System.ServiceProcess.ServiceControllerStatus.Running)
            {
                message = "Engine service already running.";
                return true;
            }

            // Starting a service still requires elevation; do it via sc.exe + UAC.
            var psi = new ProcessStartInfo("cmd.exe", $"/c sc start {IpcConstants.ServiceName}")
            {
                UseShellExecute = true,
                Verb = "runas",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
            message = "Engine service starting.";
            return true;
        }
        catch
        {
            // Not installed as a service, or elevation declined.
            message = string.Empty;
            return false;
        }
    }
}

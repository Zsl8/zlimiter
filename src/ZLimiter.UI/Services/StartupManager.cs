using System.Diagnostics;
using Microsoft.Win32;

namespace ZLimiter.UI.Services;

/// <summary>
/// Manages the "Start with Windows" option via the per-user Run key
/// (HKCU\...\Run). Per-user means no admin rights are needed to toggle it.
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ZLimiter";

    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string;
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("Could not open Run key.");

            if (enabled)
            {
                string exe = Process.GetCurrentProcess().MainModule?.FileName
                             ?? Environment.ProcessPath
                             ?? string.Empty;
                if (exe.Length > 0)
                    key.SetValue(ValueName, $"\"{exe}\" --tray");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Registry can be locked down by policy; the toggle simply won't persist.
        }
    }
}

using System.IO;

namespace ZLimiter.UI.Util;

/// <summary>
/// Lightweight, dependency-free diagnostic log for the desktop client. The UI runs as a
/// normal user and cannot reliably write to the service's ProgramData folder, so its log
/// lives under %LOCALAPPDATA%\ZLimiter\ui.log. Used to record rule create/save attempts
/// and failures so problems are never silent. Best-effort: logging never throws.
/// </summary>
public static class UiLog
{
    private static readonly object Gate = new();
    private static readonly string LogPath = BuildPath();

    private static string BuildPath()
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ZLimiter");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "ui.log");
        }
        catch
        {
            return Path.Combine(Path.GetTempPath(), "zlimiter-ui.log");
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        System.Diagnostics.Debug.WriteLine("ZLimiter " + line);
        try
        {
            lock (Gate)
            {
                // Keep the file from growing without bound across sessions.
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                    File.WriteAllText(LogPath, string.Empty);
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Diagnostics must never break the app.
        }
    }
}

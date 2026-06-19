using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ZLimiter.Core.Util;

/// <summary>
/// Resolves a PID to its process name and full executable path, with caching.
/// PID lookups happen on every sampling tick, so results are cached and the API
/// is hardened against the two common failures: the process exiting mid-lookup,
/// and access-denied on protected/system processes.
/// </summary>
public sealed class ProcessResolver
{
    private readonly record struct Entry(string Name, string Path);

    private readonly ConcurrentDictionary<int, Entry> _cache = new();

    public string GetName(int pid) => Resolve(pid).Name;
    public string GetPath(int pid) => Resolve(pid).Path;

    public (string Name, string Path) GetInfo(int pid)
    {
        var e = Resolve(pid);
        return (e.Name, e.Path);
    }

    private Entry Resolve(int pid)
    {
        if (_cache.TryGetValue(pid, out var cached))
            return cached;

        string name = pid == 0 ? "System Idle" : pid == 4 ? "System" : $"PID {pid}";
        string path = string.Empty;

        try
        {
            using var proc = Process.GetProcessById(pid);
            name = proc.ProcessName;
            path = QueryFullPath(pid) ?? SafeMainModulePath(proc) ?? string.Empty;
        }
        catch (ArgumentException)
        {
            // Process already exited — keep the placeholder name, no path.
        }
        catch (InvalidOperationException)
        {
            // Process exited between GetProcessById and property access.
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception)
        {
            // Access denied (protected process); we still have the name.
        }

        var entry = new Entry(name, path);
        _cache[pid] = entry;
        return entry;
    }

    /// <summary>Drop a PID from the cache (call when a process is seen to have exited).</summary>
    public void Forget(int pid) => _cache.TryRemove(pid, out _);

    private static string? SafeMainModulePath(Process proc)
    {
        try { return proc.MainModule?.FileName; }
        catch { return null; }
    }

    // QueryFullProcessImageName works for many processes where MainModule throws,
    // because it needs only PROCESS_QUERY_LIMITED_INFORMATION.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder buffer, ref int size);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static string? QueryFullPath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            int capacity = 1024;
            var sb = new StringBuilder(capacity);
            return QueryFullProcessImageName(handle, 0, sb, ref capacity) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

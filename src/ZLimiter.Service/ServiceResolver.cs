using System.Management;

namespace ZLimiter.Service;

/// <summary>
/// Maps a PID to the Windows services it hosts (e.g. svchost.exe hosts DnsCache, Dhcp).
/// Uses WMI (Win32_Service), refreshed at most every few seconds and cached, so the live
/// sampling loop never blocks on it. Degrades to "no services" if WMI is unavailable.
/// </summary>
public sealed class ServiceResolver
{
    private volatile Dictionary<int, string[]> _pidToServiceKeys = new();   // pid -> ["service:dnscache", ...]
    private volatile Dictionary<int, string> _pidToDisplay = new();         // pid -> "DNS Client, DHCP Client"
    private DateTime _lastRefreshUtc = DateTime.MinValue;

    public void RefreshIfStale(TimeSpan maxAge)
    {
        if (DateTime.UtcNow - _lastRefreshUtc < maxAge) return;
        Refresh();
    }

    public void Refresh()
    {
        try
        {
            var byPid = new Dictionary<int, List<(string Name, string Display)>>();
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DisplayName, ProcessId FROM Win32_Service WHERE State = 'Running'");

            foreach (ManagementBaseObject mo in searcher.Get())
            {
                using (mo)
                {
                    int pid = ToInt(mo["ProcessId"]);
                    if (pid <= 0) continue;
                    string name = mo["Name"]?.ToString() ?? string.Empty;
                    string display = mo["DisplayName"]?.ToString() ?? name;
                    if (name.Length == 0) continue;
                    if (!byPid.TryGetValue(pid, out var list)) { list = new(); byPid[pid] = list; }
                    list.Add((name, display));
                }
            }

            var keys = new Dictionary<int, string[]>(byPid.Count);
            var displayMap = new Dictionary<int, string>(byPid.Count);
            foreach (var kv in byPid)
            {
                keys[kv.Key] = kv.Value.Select(x => "service:" + x.Name.ToLowerInvariant()).ToArray();
                var names = kv.Value.Select(x => x.Display).ToList();
                displayMap[kv.Key] = string.Join(", ", names.Take(4)) + (names.Count > 4 ? $", +{names.Count - 4} more" : string.Empty);
            }

            _pidToServiceKeys = keys;
            _pidToDisplay = displayMap;
            _lastRefreshUtc = DateTime.UtcNow;
        }
        catch
        {
            // WMI not available / access denied: keep whatever we had.
        }
    }

    public string[] GetServiceKeys(int pid) =>
        _pidToServiceKeys.TryGetValue(pid, out var s) ? s : Array.Empty<string>();

    public string GetDisplay(int pid) =>
        _pidToDisplay.TryGetValue(pid, out var d) ? d : string.Empty;

    private static int ToInt(object? value)
    {
        try { return value is null ? 0 : Convert.ToInt32(value); }
        catch { return 0; }
    }
}

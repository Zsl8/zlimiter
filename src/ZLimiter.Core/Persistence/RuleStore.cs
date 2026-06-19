using System.IO;
using System.Text.Json;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;

namespace ZLimiter.Core.Persistence;

/// <summary>
/// Thread-safe JSON persistence for rules and settings under
/// C:\ProgramData\ZLimiter. Both the Service and the UI read/write here; writes
/// are atomic (temp file + replace) so a crash mid-write can't corrupt the store.
/// </summary>
public sealed class RuleStore
{
    private readonly object _gate = new();
    private readonly string _rulesPath;
    private readonly string _settingsPath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public RuleStore(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        _rulesPath = Path.Combine(dir, "rules.json");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public List<LimitRule> LoadRules()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_rulesPath)) return new List<LimitRule>();
                string json = File.ReadAllText(_rulesPath);
                return JsonSerializer.Deserialize<List<LimitRule>>(json, JsonOptions) ?? new List<LimitRule>();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A corrupt or locked file should never crash the engine; start empty.
                return new List<LimitRule>();
            }
        }
    }

    public void SaveRules(IEnumerable<LimitRule> rules)
    {
        lock (_gate)
            AtomicWrite(_rulesPath, JsonSerializer.Serialize(rules, JsonOptions));
    }

    /// <summary>Adds or replaces a rule, matching on normalized executable path.</summary>
    public void UpsertRule(LimitRule rule)
    {
        lock (_gate)
        {
            var rules = LoadRules();
            string key = LimitRule.NormalizePath(rule.ExecutablePath);
            rule.ExecutablePath = key;
            rules.RemoveAll(r => LimitRule.NormalizePath(r.ExecutablePath) == key);
            rules.Add(rule);
            AtomicWrite(_rulesPath, JsonSerializer.Serialize(rules, JsonOptions));
        }
    }

    public void RemoveRule(string executablePath)
    {
        lock (_gate)
        {
            var rules = LoadRules();
            string key = LimitRule.NormalizePath(executablePath);
            int removed = rules.RemoveAll(r => LimitRule.NormalizePath(r.ExecutablePath) == key);
            if (removed > 0)
                AtomicWrite(_rulesPath, JsonSerializer.Serialize(rules, JsonOptions));
        }
    }

    public void ResetRules()
    {
        lock (_gate)
            AtomicWrite(_rulesPath, JsonSerializer.Serialize(new List<LimitRule>(), JsonOptions));
    }

    public AppSettings LoadSettings()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_settingsPath)) return new AppSettings();
                string json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new AppSettings();
            }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_gate)
            AtomicWrite(_settingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    private static void AtomicWrite(string path, string contents)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        // File.Replace requires the destination to exist; fall back to Move on first write.
        if (File.Exists(path))
            File.Replace(tmp, path, null);
        else
            File.Move(tmp, path);
    }
}

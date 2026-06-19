using System.IO;
using System.Text.Json;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;
using ZLimiter.Core.Util;

namespace ZLimiter.Core.Persistence;

/// <summary>Persists local-API settings (localapi.json), ACL-hardened like the other admin files.</summary>
public sealed class LocalApiStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public LocalApiStore(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "localapi.json");
    }

    public LocalApiSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new LocalApiSettings();
                return JsonSerializer.Deserialize<LocalApiSettings>(File.ReadAllText(_path), JsonOptions) ?? new LocalApiSettings();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new LocalApiSettings();
            }
        }
    }

    public void Save(LocalApiSettings settings)
    {
        lock (_gate)
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
            FileHardening.HardenAcl(_path);
        }
    }
}

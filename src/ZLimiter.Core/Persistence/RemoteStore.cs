using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;
using ZLimiter.Core.Util;

namespace ZLimiter.Core.Persistence;

/// <summary>
/// Persists remote-administration settings (remote.json) under ProgramData. Stores only
/// the token's hash, never the raw token. The file is ACL-hardened so non-admins cannot
/// flip the enable flag or replace the token hash - this protects the remote-admin token,
/// independently of local app permissions (which no longer exist).
/// </summary>
public sealed class RemoteStore
{
    private readonly object _gate = new();
    private readonly string _path;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public RemoteStore(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "remote.json");
    }

    public RemoteAdminSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new RemoteAdminSettings();
                return JsonSerializer.Deserialize<RemoteAdminSettings>(File.ReadAllText(_path), JsonOptions) ?? new RemoteAdminSettings();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new RemoteAdminSettings();
            }
        }
    }

    public void Save(RemoteAdminSettings settings)
    {
        lock (_gate)
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
            FileHardening.HardenAcl(_path);
        }
    }
}

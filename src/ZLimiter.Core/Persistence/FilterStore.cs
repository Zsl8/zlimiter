using System.IO;
using System.Text.Json;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;

namespace ZLimiter.Core.Persistence;

/// <summary>
/// Thread-safe JSON persistence for reusable network filters under
/// C:\ProgramData\ZLimiter\filters.json. The UI writes here; the Service reads them
/// each tick. Atomic writes (temp + replace) avoid corruption on a crash mid-write.
/// </summary>
public sealed class FilterStore
{
    private readonly object _gate = new();
    private readonly string _path;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public FilterStore(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "filters.json");
    }

    public List<NetworkFilter> LoadFilters()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new List<NetworkFilter>();
                string json = File.ReadAllText(_path);
                return JsonSerializer.Deserialize<List<NetworkFilter>>(json, JsonOptions) ?? new List<NetworkFilter>();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new List<NetworkFilter>();
            }
        }
    }

    public void SaveFilters(IEnumerable<NetworkFilter> filters)
    {
        lock (_gate) AtomicWrite(JsonSerializer.Serialize(filters, JsonOptions));
    }

    public void Upsert(NetworkFilter filter)
    {
        lock (_gate)
        {
            var list = LoadFilters();
            list.RemoveAll(f => f.Id == filter.Id);
            list.Add(filter);
            AtomicWrite(JsonSerializer.Serialize(list, JsonOptions));
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            var list = LoadFilters();
            if (list.RemoveAll(f => f.Id == id) > 0)
                AtomicWrite(JsonSerializer.Serialize(list, JsonOptions));
        }
    }

    public NetworkFilter? Get(string id) => LoadFilters().FirstOrDefault(f => f.Id == id);

    private void AtomicWrite(string contents)
    {
        string tmp = _path + ".tmp";
        File.WriteAllText(tmp, contents);
        if (File.Exists(_path)) File.Replace(tmp, _path, null);
        else File.Move(tmp, _path);
    }
}

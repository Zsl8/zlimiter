namespace ZLimiter.Core.Models;

/// <summary>Which direction of traffic a filter applies to.</summary>
public enum FilterDirection { Both = 0, Upload = 1, Download = 2 }

/// <summary>Transport protocol a filter restricts to.</summary>
public enum FilterProtocol { Any = 0, Tcp = 1, Udp = 2 }

/// <summary>
/// A reusable, named match definition. A filter matches a connection when ALL of its
/// specified criteria match (unspecified criteria are ignored); within a list criterion
/// (IPs, domains) any entry matching is enough. Filters are referenced by rules to scope
/// enforcement to a subset of an app's traffic. Stored locally as JSON.
/// </summary>
public sealed class NetworkFilter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public List<string> Tags { get; set; } = new();

    /// <summary>Substring match on the process name (e.g. "chrome").</summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>Exact (normalized) full executable path.</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>IP rules: single "1.2.3.4", CIDR "1.2.3.0/24", or range "1.2.3.4-1.2.3.9". IPv6 ok.</summary>
    public List<string> IpRules { get; set; } = new();

    /// <summary>Domains / hostnames with optional wildcard: "youtube.com", "*.discord.com".</summary>
    public List<string> Domains { get; set; } = new();

    /// <summary>Ports as a free-text list: "443, 80, 6000-6010".</summary>
    public string Ports { get; set; } = string.Empty;

    public FilterProtocol Protocol { get; set; } = FilterProtocol.Any;

    /// <summary>Windows user that owns the process (best-effort; see limitations).</summary>
    public string WindowsUser { get; set; } = string.Empty;

    /// <summary>Network adapter / profile name (best-effort; see limitations).</summary>
    public string Adapter { get; set; } = string.Empty;

    public FilterDirection Direction { get; set; } = FilterDirection.Both;

    /// <summary>True if at least one real criterion is set (an empty filter matches nothing).</summary>
    public bool HasAnyCriteria =>
        !string.IsNullOrWhiteSpace(AppName) ||
        !string.IsNullOrWhiteSpace(ExecutablePath) ||
        IpRules.Any(s => !string.IsNullOrWhiteSpace(s)) ||
        Domains.Any(s => !string.IsNullOrWhiteSpace(s)) ||
        !string.IsNullOrWhiteSpace(Ports) ||
        Protocol != FilterProtocol.Any ||
        !string.IsNullOrWhiteSpace(WindowsUser) ||
        !string.IsNullOrWhiteSpace(Adapter) ||
        Direction != FilterDirection.Both;

    public NetworkFilter Clone()
    {
        var c = (NetworkFilter)MemberwiseClone();
        c.Tags = new List<string>(Tags);
        c.IpRules = new List<string>(IpRules);
        c.Domains = new List<string>(Domains);
        return c;
    }
}

namespace ZLimiter.Core.Persistence;

/// <summary>Compact statistics snapshot returned by the API.</summary>
public sealed class StatsSummary
{
    public long TotalDown { get; set; }
    public long TotalUp { get; set; }
    public List<AppUsage> TopApps { get; set; } = new();
}

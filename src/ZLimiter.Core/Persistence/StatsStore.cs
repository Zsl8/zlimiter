using System.IO;
using Microsoft.Data.Sqlite;
using ZLimiter.Core.Ipc;

namespace ZLimiter.Core.Persistence;

/// <summary>One app's usage over a queried range (bytes).</summary>
public sealed class AppUsage
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Down { get; set; }
    public long Up { get; set; }
    public long Total => Down + Up;
}

/// <summary>One calendar day's usage (local day), bytes.</summary>
public sealed class DayUsage
{
    public DateTime Day { get; set; }
    public long Down { get; set; }
    public long Up { get; set; }
}

/// <summary>
/// Local-only traffic-history database (SQLite, in ProgramData). The service writes
/// per-app usage bucketed by UTC hour; the UI reads aggregates for the Statistics page.
/// WAL mode lets the UI read while the service writes. Schema is versioned so future
/// updates can migrate old data instead of breaking it. Everything stays on the machine.
/// </summary>
public sealed class StatsStore : IDisposable
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly object _gate = new();

    public StatsStore(string? directory = null)
    {
        string dir = directory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "stats.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        try { Initialize(); }
        catch { /* a locked/corrupt DB must never crash the host; stats just won't record */ }
    }

    /// <summary>Current UTC hour bucket (unix-epoch hours).</summary>
    public static long CurrentHour() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600;

    /// <summary>Hour bucket for N days ago (start of that day, UTC-ish).</summary>
    public static long HourDaysAgo(int days) => CurrentHour() - days * 24L;

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=3000;";
            pragma.ExecuteNonQuery();
        }
        return conn;
    }

    private void Initialize()
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);
                CREATE TABLE IF NOT EXISTS usage (
                    path TEXT NOT NULL,
                    name TEXT NOT NULL,
                    hour INTEGER NOT NULL,
                    down INTEGER NOT NULL DEFAULT 0,
                    up   INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(path, hour)
                );
                CREATE INDEX IF NOT EXISTS ix_usage_hour ON usage(hour);";
            cmd.ExecuteNonQuery();

            ApplyMigrations(conn);
        }
    }

    private static void ApplyMigrations(SqliteConnection conn)
    {
        int current = 0;
        using (var get = conn.CreateCommand())
        {
            get.CommandText = "SELECT value FROM meta WHERE key='schema_version';";
            var v = get.ExecuteScalar();
            if (v is not null && int.TryParse(v.ToString(), out int parsed)) current = parsed;
        }

        // Future schema changes: if (current < 2) { ...alter...; current = 2; }

        if (current != SchemaVersion)
        {
            using var set = conn.CreateCommand();
            set.CommandText = "INSERT INTO meta(key,value) VALUES('schema_version',$v) " +
                              "ON CONFLICT(key) DO UPDATE SET value=$v;";
            set.Parameters.AddWithValue("$v", SchemaVersion.ToString());
            set.ExecuteNonQuery();
        }
    }

    /// <summary>Adds a batch of per-path usage deltas to the current hour bucket.</summary>
    public void FlushUsage(IEnumerable<(string Path, string Name, long Down, long Up)> rows)
    {
        long hour = CurrentHour();
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO usage(path,name,hour,down,up) VALUES($p,$n,$h,$d,$u)
                    ON CONFLICT(path,hour) DO UPDATE SET down=down+$d, up=up+$u, name=$n;";
                var pP = cmd.CreateParameter(); pP.ParameterName = "$p"; cmd.Parameters.Add(pP);
                var pN = cmd.CreateParameter(); pN.ParameterName = "$n"; cmd.Parameters.Add(pN);
                var pH = cmd.CreateParameter(); pH.ParameterName = "$h"; cmd.Parameters.Add(pH);
                var pD = cmd.CreateParameter(); pD.ParameterName = "$d"; cmd.Parameters.Add(pD);
                var pU = cmd.CreateParameter(); pU.ParameterName = "$u"; cmd.Parameters.Add(pU);

                foreach (var r in rows)
                {
                    if (string.IsNullOrEmpty(r.Path) || (r.Down == 0 && r.Up == 0)) continue;
                    pP.Value = r.Path;
                    pN.Value = r.Name ?? string.Empty;
                    pH.Value = hour;
                    pD.Value = r.Down;
                    pU.Value = r.Up;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch { /* never let a stats write break monitoring */ }
        }
    }

    public (long Down, long Up) GetTotals(long fromHour)
    {
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(down),0), COALESCE(SUM(up),0) FROM usage WHERE hour >= $h;";
            cmd.Parameters.AddWithValue("$h", fromHour);
            using var r = cmd.ExecuteReader();
            if (r.Read()) return (r.GetInt64(0), r.GetInt64(1));
        }
        catch { /* ignore */ }
        return (0, 0);
    }

    /// <summary>Total bytes (down+up) for one normalized path since <paramref name="fromHour"/>.</summary>
    public long GetPathTotal(string path, long fromHour)
    {
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(down),0)+COALESCE(SUM(up),0) FROM usage WHERE path=$p AND hour>=$h;";
            cmd.Parameters.AddWithValue("$p", path ?? string.Empty);
            cmd.Parameters.AddWithValue("$h", fromHour);
            var v = cmd.ExecuteScalar();
            return v is null || v is DBNull ? 0L : Convert.ToInt64(v);
        }
        catch { return 0L; }
    }

    public List<AppUsage> GetTopApps(long fromHour, int limit)
    {
        var list = new List<AppUsage>();
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT path, MAX(name) AS name, SUM(down) AS d, SUM(up) AS u
                FROM usage WHERE hour >= $h
                GROUP BY path ORDER BY (SUM(down)+SUM(up)) DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$h", fromHour);
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new AppUsage
                {
                    Path = r.IsDBNull(0) ? "" : r.GetString(0),
                    Name = r.IsDBNull(1) ? "" : r.GetString(1),
                    Down = r.GetInt64(2),
                    Up = r.GetInt64(3)
                });
        }
        catch { /* ignore */ }
        return list;
    }

    /// <summary>Daily totals from <paramref name="fromHour"/> to now (local calendar days).</summary>
    public List<DayUsage> GetDaily(long fromHour)
    {
        var byDay = new Dictionary<DateTime, DayUsage>();
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT hour, SUM(down), SUM(up) FROM usage WHERE hour >= $h GROUP BY hour;";
            cmd.Parameters.AddWithValue("$h", fromHour);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long hour = r.GetInt64(0);
                DateTime day = DateTimeOffset.FromUnixTimeSeconds(hour * 3600).ToLocalTime().Date;
                if (!byDay.TryGetValue(day, out var du)) { du = new DayUsage { Day = day }; byDay[day] = du; }
                du.Down += r.GetInt64(1);
                du.Up += r.GetInt64(2);
            }
        }
        catch { /* ignore */ }
        return byDay.Values.OrderBy(d => d.Day).ToList();
    }

    /// <summary>Per-hour totals for the last <paramref name="hours"/> hours, optional single app.</summary>
    public (long Down, long Up)[] GetHourly(int hours, string? path = null)
    {
        var result = new (long, long)[hours];
        long startHour = CurrentHour() - (hours - 1);
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = path is null
                ? "SELECT hour, SUM(down), SUM(up) FROM usage WHERE hour >= $h GROUP BY hour;"
                : "SELECT hour, down, up FROM usage WHERE hour >= $h AND path = $p;";
            cmd.Parameters.AddWithValue("$h", startHour);
            if (path is not null) cmd.Parameters.AddWithValue("$p", path);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long hour = r.GetInt64(0);
                int idx = (int)(hour - startHour);
                if (idx >= 0 && idx < hours) result[idx] = (r.GetInt64(1), r.GetInt64(2));
            }
        }
        catch { /* ignore */ }
        return result;
    }

    public void Dispose() { /* connections are opened per-call and disposed; nothing held */ }
}

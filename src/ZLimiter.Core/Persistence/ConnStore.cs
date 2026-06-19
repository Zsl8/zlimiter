using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;

namespace ZLimiter.Core.Persistence;

/// <summary>
/// Local-only connection history + event log (SQLite, in ProgramData). The service
/// upserts live connections and appends log events; the UI reads them back with
/// search/filter. WAL mode allows the UI to read while the service writes. Only
/// connection metadata is stored (never payload). Retention cleanup keeps it bounded.
/// </summary>
public sealed class ConnStore : IDisposable
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly object _gate = new();

    public ConnStore(string? directory = null)
    {
        string dir = directory ?? IpcConstants.DataDirectory;
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "connections.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        try { Initialize(); }
        catch { /* a locked/corrupt DB must never crash the host */ }
    }

    public static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=3000;";
        pragma.ExecuteNonQuery();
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
                CREATE TABLE IF NOT EXISTS connections (
                    ckey TEXT PRIMARY KEY,
                    pid INTEGER, name TEXT, path TEXT,
                    proto INTEGER, local_port INTEGER,
                    remote_addr TEXT, remote_host TEXT, remote_port INTEGER,
                    sent INTEGER, recv INTEGER,
                    first_seen INTEGER, last_seen INTEGER, status INTEGER
                );
                CREATE INDEX IF NOT EXISTS ix_conn_last ON connections(last_seen);
                CREATE TABLE IF NOT EXISTS events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts INTEGER, type INTEGER,
                    pid INTEGER, name TEXT, path TEXT,
                    proto INTEGER, local_port INTEGER,
                    remote_addr TEXT, remote_host TEXT, remote_port INTEGER,
                    rule_name TEXT, detail TEXT
                );
                CREATE INDEX IF NOT EXISTS ix_evt_ts ON events(ts);";
            cmd.ExecuteNonQuery();

            int current = 0;
            using (var get = conn.CreateCommand())
            {
                get.CommandText = "SELECT value FROM meta WHERE key='schema_version';";
                var v = get.ExecuteScalar();
                if (v is not null && int.TryParse(v.ToString(), out int parsed)) current = parsed;
            }
            // Future migrations: if (current < 2) { ...; current = 2; }
            if (current != SchemaVersion)
            {
                using var set = conn.CreateCommand();
                set.CommandText = "INSERT INTO meta(key,value) VALUES('schema_version',$v) " +
                                  "ON CONFLICT(key) DO UPDATE SET value=$v;";
                set.Parameters.AddWithValue("$v", SchemaVersion.ToString());
                set.ExecuteNonQuery();
            }
        }
    }

    public void UpsertConnections(IReadOnlyList<ConnectionInfo> rows)
    {
        if (rows.Count == 0) return;
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO connections
                        (ckey,pid,name,path,proto,local_port,remote_addr,remote_host,remote_port,sent,recv,first_seen,last_seen,status)
                    VALUES ($k,$pid,$n,$p,$pr,$lp,$ra,$rh,$rp,$s,$r,$fs,$ls,$st)
                    ON CONFLICT(ckey) DO UPDATE SET
                        sent=$s, recv=$r, last_seen=$ls, status=$st,
                        name=$n, path=$p,
                        remote_host=CASE WHEN $rh<>'' THEN $rh ELSE remote_host END;";
                var pk = Add(cmd, "$k"); var ppid = Add(cmd, "$pid"); var pn = Add(cmd, "$n");
                var pp = Add(cmd, "$p"); var ppr = Add(cmd, "$pr"); var plp = Add(cmd, "$lp");
                var pra = Add(cmd, "$ra"); var prh = Add(cmd, "$rh"); var prp = Add(cmd, "$rp");
                var ps = Add(cmd, "$s"); var pr = Add(cmd, "$r"); var pfs = Add(cmd, "$fs");
                var pls = Add(cmd, "$ls"); var pst = Add(cmd, "$st");

                foreach (var c in rows)
                {
                    pk.Value = c.Key; ppid.Value = c.Pid; pn.Value = c.ProcessName ?? "";
                    pp.Value = c.ExecutablePath ?? ""; ppr.Value = (int)c.Protocol; plp.Value = c.LocalPort;
                    pra.Value = c.RemoteAddress ?? ""; prh.Value = c.RemoteHost ?? ""; prp.Value = c.RemotePort;
                    ps.Value = c.BytesSent; pr.Value = c.BytesReceived; pfs.Value = c.FirstSeenUnix;
                    pls.Value = c.LastSeenUnix; pst.Value = (int)c.Status;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch { /* never let a history write break monitoring */ }
        }
    }

    public void InsertEvents(IReadOnlyList<ConnectionEvent> events)
    {
        if (events.Count == 0) return;
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO events
                        (ts,type,pid,name,path,proto,local_port,remote_addr,remote_host,remote_port,rule_name,detail)
                    VALUES ($ts,$ty,$pid,$n,$p,$pr,$lp,$ra,$rh,$rp,$rn,$d);";
                var pts = Add(cmd, "$ts"); var pty = Add(cmd, "$ty"); var ppid = Add(cmd, "$pid");
                var pn = Add(cmd, "$n"); var pp = Add(cmd, "$p"); var ppr = Add(cmd, "$pr");
                var plp = Add(cmd, "$lp"); var pra = Add(cmd, "$ra"); var prh = Add(cmd, "$rh");
                var prp = Add(cmd, "$rp"); var prn = Add(cmd, "$rn"); var pd = Add(cmd, "$d");

                foreach (var e in events)
                {
                    pts.Value = e.TimestampUnix; pty.Value = (int)e.Type; ppid.Value = e.Pid;
                    pn.Value = e.ProcessName ?? ""; pp.Value = e.ExecutablePath ?? ""; ppr.Value = (int)e.Protocol;
                    plp.Value = e.LocalPort; pra.Value = e.RemoteAddress ?? ""; prh.Value = e.RemoteHost ?? "";
                    prp.Value = e.RemotePort; prn.Value = e.RuleName ?? ""; pd.Value = e.Detail ?? "";
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch { /* ignore */ }
        }
    }

    public List<ConnectionInfo> GetConnections(string? search, int? status, int limit)
    {
        var list = new List<ConnectionInfo>();
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            var sb = new StringBuilder(
                "SELECT ckey,pid,name,path,proto,local_port,remote_addr,remote_host,remote_port,sent,recv,first_seen,last_seen,status FROM connections");
            var where = new List<string>();
            if (status.HasValue) { where.Add("status=$st"); cmd.Parameters.AddWithValue("$st", status.Value); }
            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Add("(name LIKE $q OR path LIKE $q OR remote_addr LIKE $q OR remote_host LIKE $q OR CAST(remote_port AS TEXT) LIKE $q)");
                cmd.Parameters.AddWithValue("$q", "%" + search.Trim() + "%");
            }
            if (where.Count > 0) sb.Append(" WHERE ").Append(string.Join(" AND ", where));
            sb.Append(" ORDER BY last_seen DESC LIMIT $lim;");
            cmd.Parameters.AddWithValue("$lim", limit);
            cmd.CommandText = sb.ToString();

            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new ConnectionInfo
                {
                    Key = r.GetString(0), Pid = r.GetInt32(1), ProcessName = r.GetString(2),
                    ExecutablePath = r.GetString(3), Protocol = (ConnProtocol)r.GetInt32(4),
                    LocalPort = r.GetInt32(5), RemoteAddress = r.GetString(6), RemoteHost = r.GetString(7),
                    RemotePort = r.GetInt32(8), BytesSent = r.GetInt64(9), BytesReceived = r.GetInt64(10),
                    FirstSeenUnix = r.GetInt64(11), LastSeenUnix = r.GetInt64(12), Status = (ConnStatus)r.GetInt32(13)
                });
        }
        catch { /* ignore */ }
        return list;
    }

    public List<ConnectionEvent> GetEvents(string? search, int? type, long? sinceUnix, int limit)
    {
        var list = new List<ConnectionEvent>();
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            var sb = new StringBuilder(
                "SELECT ts,type,pid,name,path,proto,local_port,remote_addr,remote_host,remote_port,rule_name,detail FROM events");
            var where = new List<string>();
            if (type.HasValue) { where.Add("type=$ty"); cmd.Parameters.AddWithValue("$ty", type.Value); }
            if (sinceUnix.HasValue) { where.Add("ts>=$since"); cmd.Parameters.AddWithValue("$since", sinceUnix.Value); }
            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Add("(name LIKE $q OR path LIKE $q OR remote_addr LIKE $q OR remote_host LIKE $q OR rule_name LIKE $q)");
                cmd.Parameters.AddWithValue("$q", "%" + search.Trim() + "%");
            }
            if (where.Count > 0) sb.Append(" WHERE ").Append(string.Join(" AND ", where));
            sb.Append(" ORDER BY ts DESC, id DESC LIMIT $lim;");
            cmd.Parameters.AddWithValue("$lim", limit);
            cmd.CommandText = sb.ToString();

            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new ConnectionEvent
                {
                    TimestampUnix = r.GetInt64(0), Type = (ConnEventType)r.GetInt32(1), Pid = r.GetInt32(2),
                    ProcessName = r.GetString(3), ExecutablePath = r.GetString(4), Protocol = (ConnProtocol)r.GetInt32(5),
                    LocalPort = r.GetInt32(6), RemoteAddress = r.GetString(7), RemoteHost = r.GetString(8),
                    RemotePort = r.GetInt32(9), RuleName = r.GetString(10), Detail = r.GetString(11)
                });
        }
        catch { /* ignore */ }
        return list;
    }

    /// <summary>Deletes data older than the retention window and trims the event log to a max row count.</summary>
    public void Cleanup(int retentionDays, int maxEvents)
    {
        lock (_gate)
        {
            try
            {
                long cutoff = NowUnix() - (long)Math.Max(1, retentionDays) * 86400L;
                using var conn = Open();
                using (var c1 = conn.CreateCommand())
                {
                    c1.CommandText = "DELETE FROM events WHERE ts < $c; " +
                                     "DELETE FROM connections WHERE last_seen < $c AND status=1;";
                    c1.Parameters.AddWithValue("$c", cutoff);
                    c1.ExecuteNonQuery();
                }
                using (var c2 = conn.CreateCommand())
                {
                    c2.CommandText = "DELETE FROM events WHERE id NOT IN " +
                                     "(SELECT id FROM events ORDER BY id DESC LIMIT $m);";
                    c2.Parameters.AddWithValue("$m", Math.Max(100, maxEvents));
                    c2.ExecuteNonQuery();
                }
            }
            catch { /* ignore */ }
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM events; DELETE FROM connections;";
                cmd.ExecuteNonQuery();
            }
            catch { /* ignore */ }
        }
    }

    private static SqliteParameter Add(SqliteCommand cmd, string name)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        cmd.Parameters.Add(p);
        return p;
    }

    public void Dispose() { /* per-call connections; nothing held */ }
}

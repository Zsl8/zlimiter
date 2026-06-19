namespace ZLimiter.Core.Models;

public enum ConnProtocol { Tcp = 0, Udp = 1 }

public enum ConnStatus { Active = 0, Closed = 1 }

/// <summary>
/// Kinds of events shown in the Connection Log. The first four describe a
/// connection's lifecycle/disposition; the last three describe rule activity.
/// </summary>
public enum ConnEventType
{
    Created = 0,
    Closed = 1,
    Allowed = 2,
    Blocked = 3,
    LimitApplied = 4,
    RuleApplied = 5,
    RuleChanged = 6,
    RuleRemoved = 7
}

/// <summary>
/// One observed connection (5-tuple) and its running totals. Only connection
/// metadata is stored - never payload contents - and it all stays on this PC.
/// </summary>
public sealed class ConnectionInfo
{
    /// <summary>Stable identity: pid|proto|localPort|remoteAddr|remotePort|firstSeen.</summary>
    public string Key { get; set; } = string.Empty;
    public int Pid { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public ConnProtocol Protocol { get; set; }
    public int LocalPort { get; set; }
    public string RemoteAddress { get; set; } = string.Empty;
    public string RemoteHost { get; set; } = string.Empty;
    public int RemotePort { get; set; }
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
    public long FirstSeenUnix { get; set; }
    public long LastSeenUnix { get; set; }
    public ConnStatus Status { get; set; }

    public int DurationSeconds => (int)Math.Max(0, LastSeenUnix - FirstSeenUnix);
}

/// <summary>One entry in the Connection Log.</summary>
public sealed class ConnectionEvent
{
    public long TimestampUnix { get; set; }
    public ConnEventType Type { get; set; }
    public int Pid { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public ConnProtocol Protocol { get; set; }
    public int LocalPort { get; set; }
    public string RemoteAddress { get; set; } = string.Empty;
    public string RemoteHost { get; set; } = string.Empty;
    public int RemotePort { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

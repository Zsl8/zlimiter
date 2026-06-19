using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>One connection row in the History tab.</summary>
public sealed class ConnRowViewModel
{
    public ImageSource Icon { get; init; } = ProcessIconExtractor.GetIcon(null);
    public string AppName { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string RemoteText { get; init; } = string.Empty;
    public string RemoteSub { get; init; } = string.Empty;
    public string ProtocolText { get; init; } = string.Empty;
    public int RemotePort { get; init; }
    public int LocalPort { get; init; }
    public string SentText { get; init; } = string.Empty;
    public string RecvText { get; init; } = string.Empty;
    public string FirstSeenText { get; init; } = string.Empty;
    public string LastSeenText { get; init; } = string.Empty;
    public string DurationText { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public bool IsActive { get; init; }

    public ICommand? LimitCommand { get; init; }
    public ICommand? BlockCommand { get; init; }
    public ICommand? IgnoreCommand { get; init; }
    public ICommand? CreateFilterCommand { get; init; }
    public ICommand? ViewInfoCommand { get; init; }
}

/// <summary>One event row in the Log tab.</summary>
public sealed class EventRowViewModel
{
    public ImageSource Icon { get; init; } = ProcessIconExtractor.GetIcon(null);
    public string TimeText { get; init; } = string.Empty;
    public string TypeText { get; init; } = string.Empty;
    public string BadgeKind { get; init; } = "normal"; // normal | allowed | blocked | limited | rule
    public string AppName { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string RuleName { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;

    public ICommand? LimitCommand { get; init; }
    public ICommand? BlockCommand { get; init; }
    public ICommand? IgnoreCommand { get; init; }
    public ICommand? CreateFilterCommand { get; init; }
    public ICommand? ViewInfoCommand { get; init; }
}

/// <summary>
/// Connection History + Connection Log page. Reads the local connections.db on a
/// timer (off-thread) and projects rows with search/filtering. The view is read-only,
/// but each row offers quick actions (limit / block / ignore the app, create a filter
/// from the connection, view info) that route through the shared overlay + IPC.
/// </summary>
public sealed class ConnectionsViewModel : ObservableObject
{
    private readonly ConnStore _store = new();
    private readonly GeoIpService _geo = new();
    private readonly DispatcherTimer _timer;
    private readonly IpcClient _ipc;
    private readonly Action<string, string, RuleType?> _openEditForApp;
    private readonly Action<string, string, int, bool> _createFilter;
    private bool _refreshing;

    public ConnectionsViewModel(IpcClient ipc,
        Action<string, string, RuleType?> openEditForApp,
        Action<string, string, int, bool> createFilter)
    {
        _ipc = ipc;
        _openEditForApp = openEditForApp;
        _createFilter = createFilter;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => Refresh();
    }

    public ObservableCollection<ConnRowViewModel> Connections { get; } = new();
    public ObservableCollection<EventRowViewModel> Events { get; } = new();

    public string[] StatusFilters { get; } = { "All connections", "Active only", "Closed only" };
    public string[] EventTypeFilters { get; } =
    {
        "All events", "Created", "Closed", "Allowed", "Blocked",
        "Limit applied", "Rule applied", "Rule changed", "Rule removed"
    };
    public string[] TimeRangeFilters { get; } = { "All time", "Last hour", "Last 24 hours", "Last 7 days" };

    private string _connSearch = string.Empty;
    public string ConnSearch { get => _connSearch; set { if (SetProperty(ref _connSearch, value)) Refresh(); } }

    private int _statusIndex;
    public int StatusIndex { get => _statusIndex; set { if (SetProperty(ref _statusIndex, value)) Refresh(); } }

    private string _eventSearch = string.Empty;
    public string EventSearch { get => _eventSearch; set { if (SetProperty(ref _eventSearch, value)) Refresh(); } }

    private int _eventTypeIndex;
    public int EventTypeIndex { get => _eventTypeIndex; set { if (SetProperty(ref _eventTypeIndex, value)) Refresh(); } }

    private int _timeRangeIndex;
    public int TimeRangeIndex { get => _timeRangeIndex; set { if (SetProperty(ref _timeRangeIndex, value)) Refresh(); } }

    private string _summary = string.Empty;
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public void Activate() { _geo.Enabled = new RuleStore().LoadSettings().GeoIpEnabled; _timer.Start(); Refresh(); }
    public void Deactivate() => _timer.Stop();

    private void QuickLimit(string path, string name) => _openEditForApp(path, name, RuleType.Limit);
    private void QuickIgnore(string path, string name) => _openEditForApp(path, name, RuleType.Ignore);
    private void QuickViewInfo(string path, string name) => _openEditForApp(path, name, null);

    private void QuickBlock(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var rule = new LimitRule
        {
            ExecutablePath = path,
            DisplayName = name,
            Name = name,
            Type = RuleType.Block,
            UseTrafficShaping = false,
            BlockMode = BlockMode.Deny,
            Enabled = true
        };
        _ = _ipc.SetRuleAsync(rule);
    }

    private void QuickCreateFilter(string addr, string host, int port, bool isTcp) =>
        _createFilter(addr, host, port, isTcp);

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;

        string connSearch = _connSearch;
        int? status = _statusIndex switch { 1 => 0, 2 => 1, _ => (int?)null };
        string eventSearch = _eventSearch;
        int? type = _eventTypeIndex == 0 ? null : _eventTypeIndex - 1;
        long? since = _timeRangeIndex switch
        {
            1 => ConnStore.NowUnix() - 3600,
            2 => ConnStore.NowUnix() - 86400,
            3 => ConnStore.NowUnix() - 7 * 86400L,
            _ => (long?)null
        };

        Task.Run(() =>
        {
            var conns = _store.GetConnections(connSearch, status, 600);
            var events = _store.GetEvents(eventSearch, type, since, 600);

            var connRows = new List<ConnRowViewModel>(conns.Count);
            int active = 0;
            foreach (var c in conns)
            {
                if (c.Status == ConnStatus.Active) active++;
                bool hasHost = !string.IsNullOrWhiteSpace(c.RemoteHost);
                string name = FriendlyName(c.ProcessName, c.ExecutablePath, c.Pid);
                string path = c.ExecutablePath;
                string addr = c.RemoteAddress, host = c.RemoteHost;
                int rport = c.RemotePort;
                bool tcp = c.Protocol == ConnProtocol.Tcp;
                connRows.Add(new ConnRowViewModel
                {
                    Icon = ProcessIconExtractor.GetIcon(c.ExecutablePath),
                    AppName = name,
                    Detail = c.ExecutablePath,
                    RemoteText = hasHost ? c.RemoteHost : c.RemoteAddress,
                    RemoteSub = hasHost ? c.RemoteAddress : string.Empty,
                    ProtocolText = tcp ? "TCP" : "UDP",
                    RemotePort = c.RemotePort,
                    LocalPort = c.LocalPort,
                    SentText = SpeedFormatter.Size(c.BytesSent),
                    RecvText = SpeedFormatter.Size(c.BytesReceived),
                    FirstSeenText = TimeText(c.FirstSeenUnix),
                    LastSeenText = TimeText(c.LastSeenUnix),
                    DurationText = Duration(c.DurationSeconds),
                    StatusText = c.Status == ConnStatus.Active ? "Active" : "Closed",
                    Location = _geo.Lookup(addr),
                    IsActive = c.Status == ConnStatus.Active,
                    LimitCommand = new RelayCommand(() => QuickLimit(path, name)),
                    BlockCommand = new RelayCommand(() => QuickBlock(path, name)),
                    IgnoreCommand = new RelayCommand(() => QuickIgnore(path, name)),
                    CreateFilterCommand = new RelayCommand(() => QuickCreateFilter(addr, host, rport, tcp)),
                    ViewInfoCommand = new RelayCommand(() => QuickViewInfo(path, name))
                });
            }

            var eventRows = new List<EventRowViewModel>(events.Count);
            foreach (var e in events)
            {
                var (text, badge) = TypeInfo(e.Type);
                bool hasHost = !string.IsNullOrWhiteSpace(e.RemoteHost);
                string remote = hasHost ? e.RemoteHost : e.RemoteAddress;
                string detail = string.IsNullOrEmpty(remote)
                    ? string.Empty
                    : $"{remote}:{e.RemotePort}  ({(e.Protocol == ConnProtocol.Tcp ? "TCP" : "UDP")})";
                string name = FriendlyName(e.ProcessName, e.ExecutablePath, e.Pid);
                string path = e.ExecutablePath;
                string addr = e.RemoteAddress, host = e.RemoteHost;
                int rport = e.RemotePort;
                bool tcp = e.Protocol == ConnProtocol.Tcp;
                eventRows.Add(new EventRowViewModel
                {
                    Icon = ProcessIconExtractor.GetIcon(e.ExecutablePath),
                    TimeText = TimeText(e.TimestampUnix),
                    TypeText = text,
                    BadgeKind = badge,
                    AppName = name,
                    Detail = detail,
                    RuleName = e.RuleName,
                    Location = _geo.Lookup(addr),
                    LimitCommand = new RelayCommand(() => QuickLimit(path, name)),
                    BlockCommand = new RelayCommand(() => QuickBlock(path, name)),
                    IgnoreCommand = new RelayCommand(() => QuickIgnore(path, name)),
                    CreateFilterCommand = new RelayCommand(() => QuickCreateFilter(addr, host, rport, tcp)),
                    ViewInfoCommand = new RelayCommand(() => QuickViewInfo(path, name))
                });
            }

            Application.Current?.Dispatcher.Invoke(() =>
            {
                Connections.Clear();
                foreach (var r in connRows) Connections.Add(r);
                Events.Clear();
                foreach (var r in eventRows) Events.Add(r);
                Summary = $"{conns.Count} connections ({active} active)   -   {events.Count} log entries";
                _refreshing = false;
            });
        });
    }

    private static string FriendlyName(string name, string path, int pid)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name;
        if (!string.IsNullOrWhiteSpace(path)) return System.IO.Path.GetFileName(path);
        return pid > 0 ? "PID " + pid : "Unknown";
    }

    private static string TimeText(long unix)
    {
        if (unix <= 0) return "-";
        return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("MMM d  HH:mm:ss");
    }

    private static string Duration(int seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds}s";
        return $"{t.Seconds}s";
    }

    private static (string Text, string Badge) TypeInfo(ConnEventType t) => t switch
    {
        ConnEventType.Created => ("Connection created", "normal"),
        ConnEventType.Closed => ("Connection closed", "normal"),
        ConnEventType.Allowed => ("Allowed", "allowed"),
        ConnEventType.Blocked => ("Blocked", "blocked"),
        ConnEventType.LimitApplied => ("Limit applied", "limited"),
        ConnEventType.RuleApplied => ("Rule applied", "rule"),
        ConnEventType.RuleChanged => ("Rule changed", "rule"),
        ConnEventType.RuleRemoved => ("Rule removed", "rule"),
        _ => (t.ToString(), "normal")
    };
}

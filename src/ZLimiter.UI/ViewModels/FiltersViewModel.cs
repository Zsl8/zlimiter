using System.Collections.ObjectModel;
using System.Net;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Filtering;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;

namespace ZLimiter.UI.ViewModels;

/// <summary>One filter in the master list.</summary>
public sealed class FilterRowViewModel : ObservableObject
{
    private readonly Action<NetworkFilter> _onToggle;
    public NetworkFilter Filter { get; }

    public FilterRowViewModel(NetworkFilter filter, Action<NetworkFilter> onToggle)
    {
        Filter = filter;
        _onToggle = onToggle;
    }

    public string Name => string.IsNullOrWhiteSpace(Filter.Name) ? "(unnamed filter)" : Filter.Name;
    public string Summary => FilterSummary.Describe(Filter);

    public bool Enabled
    {
        get => Filter.Enabled;
        set { if (value != Filter.Enabled) { Filter.Enabled = value; OnPropertyChanged(); _onToggle(Filter); } }
    }
}

/// <summary>Builds a short human description of a filter's criteria.</summary>
public static class FilterSummary
{
    public static string Describe(NetworkFilter f)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(f.AppName)) parts.Add("app:" + f.AppName);
        if (!string.IsNullOrWhiteSpace(f.ExecutablePath)) parts.Add("path");
        var ips = f.IpRules.FindAll(s => !string.IsNullOrWhiteSpace(s));
        if (ips.Count > 0) parts.Add(ips.Count == 1 ? "IP " + ips[0] : ips.Count + " IP rules");
        var doms = f.Domains.FindAll(s => !string.IsNullOrWhiteSpace(s));
        if (doms.Count > 0) parts.Add(doms.Count == 1 ? doms[0] : doms.Count + " domains");
        if (!string.IsNullOrWhiteSpace(f.Ports)) parts.Add("ports " + f.Ports);
        if (f.Protocol != FilterProtocol.Any) parts.Add(f.Protocol.ToString().ToUpperInvariant());
        if (f.Direction != FilterDirection.Both) parts.Add(f.Direction.ToString().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(f.WindowsUser)) parts.Add("user:" + f.WindowsUser);
        if (!string.IsNullOrWhiteSpace(f.Adapter)) parts.Add("adapter:" + f.Adapter);
        return parts.Count == 0 ? "No criteria yet" : string.Join("  -  ", parts);
    }
}

/// <summary>
/// Filters page: a list of reusable filters plus an inline editor for the selected one.
/// Filters are saved to filters.json; the service reloads them within a few seconds.
/// </summary>
public sealed class FiltersViewModel : ObservableObject
{
    private readonly FilterStore _store = new();
    private readonly IpcClient _ipc;

    public ObservableCollection<FilterRowViewModel> Filters { get; } = new();

    public FiltersViewModel(IpcClient ipc)
    {
        _ipc = ipc;
        NewFilterCommand = new RelayCommand(NewFilter);
        DuplicateCommand = new RelayCommand(DuplicateSelected, () => _selected is not null);
        DeleteCommand = new RelayCommand(DeleteSelected, () => _selected is not null);
    }

    public RelayCommand NewFilterCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand DeleteCommand { get; }

    private FilterRowViewModel? _selected;
    public FilterRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            DuplicateCommand.NotifyCanExecuteChanged();
            DeleteCommand.NotifyCanExecuteChanged();
            Editor = value is null ? null : new FilterEditViewModel(value.Filter, SaveFilter, _ipc);
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private FilterEditViewModel? _editor;
    public FilterEditViewModel? Editor { get => _editor; private set => SetProperty(ref _editor, value); }

    public bool HasSelection => _selected is not null;

    public bool IsEmpty => Filters.Count == 0;

    public void Load()
    {
        string? keepId = _selected?.Filter.Id;
        Filters.Clear();
        foreach (var f in _store.LoadFilters().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            Filters.Add(new FilterRowViewModel(f, OnToggle));
        OnPropertyChanged(nameof(IsEmpty));

        Selected = Filters.FirstOrDefault(r => r.Filter.Id == keepId) ?? Filters.FirstOrDefault();
    }

    private void OnToggle(NetworkFilter f) => _store.Upsert(f);

    private void NewFilter()
    {
        var f = new NetworkFilter { Name = "New filter" };
        _store.Upsert(f);
        Load();
        Selected = Filters.FirstOrDefault(r => r.Filter.Id == f.Id);
    }

    private void DuplicateSelected()
    {
        if (_selected is null) return;
        var copy = _selected.Filter.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = _selected.Filter.Name + " (copy)";
        _store.Upsert(copy);
        Load();
        Selected = Filters.FirstOrDefault(r => r.Filter.Id == copy.Id);
    }

    private void DeleteSelected()
    {
        if (_selected is null) return;
        var confirm = MessageBox.Show(
            $"Delete the filter \"{_selected.Filter.Name}\"? Rules that use it will stop matching.",
            "Delete filter", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _store.Remove(_selected.Filter.Id);
        Load();
    }

    private void SaveFilter(NetworkFilter f)
    {
        _store.Upsert(f);
        Load();
        Selected = Filters.FirstOrDefault(r => r.Filter.Id == f.Id);
    }

    /// <summary>Creates and selects a new filter prefilled from a connection's endpoint.</summary>
    public void CreateFromConnection(string addr, string host, int port, bool isTcp)
    {
        var f = new NetworkFilter
        {
            Name = (!string.IsNullOrWhiteSpace(host) ? host : addr) + " filter",
            Protocol = isTcp ? FilterProtocol.Tcp : FilterProtocol.Udp
        };
        if (!string.IsNullOrWhiteSpace(host)) f.Domains.Add(host.Trim());
        else if (!string.IsNullOrWhiteSpace(addr)) f.IpRules.Add(addr.Trim());
        if (port > 0) f.Ports = port.ToString();

        _store.Upsert(f);
        Load();
        Selected = Filters.FirstOrDefault(r => r.Filter.Id == f.Id);
    }
}

/// <summary>Editor for a single filter, plus a live match preview and rule creation.</summary>
public sealed class FilterEditViewModel : ObservableObject
{
    private readonly NetworkFilter _original;
    private readonly Action<NetworkFilter> _save;
    private readonly IpcClient _ipc;

    public FilterEditViewModel(NetworkFilter filter, Action<NetworkFilter> save, IpcClient ipc)
    {
        _original = filter;
        _save = save;
        _ipc = ipc;

        _name = filter.Name;
        _description = filter.Description;
        _enabled = filter.Enabled;
        _tagsText = string.Join(", ", filter.Tags);
        _appName = filter.AppName;
        _executablePath = filter.ExecutablePath;
        _ipRulesText = string.Join(Environment.NewLine, filter.IpRules);
        _domainsText = string.Join(Environment.NewLine, filter.Domains);
        _ports = filter.Ports;
        _protocolIndex = (int)filter.Protocol;
        _directionIndex = (int)filter.Direction;
        _windowsUser = filter.WindowsUser;
        _adapter = filter.Adapter;

        SaveCommand = new RelayCommand(Save);
        PreviewCommand = new RelayCommand(Preview);
        CreateBlockRuleCommand = new AsyncRelayCommand(() => CreateRuleAsync(block: true));
        CreateLimitRuleCommand = new AsyncRelayCommand(() => CreateRuleAsync(block: false));
    }

    public string[] ProtocolOptions { get; } = { "Any protocol", "TCP only", "UDP only" };
    public string[] DirectionOptions { get; } = { "Both directions", "Upload only", "Download only" };

    public RelayCommand SaveCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public AsyncRelayCommand CreateBlockRuleCommand { get; }
    public AsyncRelayCommand CreateLimitRuleCommand { get; }

    private string _name;
    public string Name { get => _name; set => SetProperty(ref _name, value); }

    private string _description;
    public string Description { get => _description; set => SetProperty(ref _description, value); }

    private bool _enabled;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    private string _tagsText;
    public string TagsText { get => _tagsText; set => SetProperty(ref _tagsText, value); }

    private string _appName;
    public string AppName { get => _appName; set => SetProperty(ref _appName, value); }

    private string _executablePath;
    public string ExecutablePath { get => _executablePath; set => SetProperty(ref _executablePath, value); }

    private string _ipRulesText;
    public string IpRulesText { get => _ipRulesText; set => SetProperty(ref _ipRulesText, value); }

    private string _domainsText;
    public string DomainsText { get => _domainsText; set => SetProperty(ref _domainsText, value); }

    private string _ports;
    public string Ports { get => _ports; set => SetProperty(ref _ports, value); }

    private int _protocolIndex;
    public int ProtocolIndex { get => _protocolIndex; set => SetProperty(ref _protocolIndex, value); }

    private int _directionIndex;
    public int DirectionIndex { get => _directionIndex; set => SetProperty(ref _directionIndex, value); }

    private string _windowsUser;
    public string WindowsUser { get => _windowsUser; set => SetProperty(ref _windowsUser, value); }

    private string _adapter;
    public string Adapter { get => _adapter; set => SetProperty(ref _adapter, value); }

    private string _status = string.Empty;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    private string _preview = string.Empty;
    public string PreviewText { get => _preview; private set => SetProperty(ref _preview, value); }

    private NetworkFilter BuildFilter()
    {
        var f = _original.Clone();
        f.Name = (_name ?? string.Empty).Trim();
        f.Description = _description ?? string.Empty;
        f.Enabled = _enabled;
        f.Tags = SplitList(_tagsText, ',');
        f.AppName = (_appName ?? string.Empty).Trim();
        f.ExecutablePath = (_executablePath ?? string.Empty).Trim();
        f.IpRules = SplitLines(_ipRulesText);
        f.Domains = SplitLines(_domainsText);
        f.Ports = (_ports ?? string.Empty).Trim();
        f.Protocol = (FilterProtocol)_protocolIndex;
        f.Direction = (FilterDirection)_directionIndex;
        f.WindowsUser = (_windowsUser ?? string.Empty).Trim();
        f.Adapter = (_adapter ?? string.Empty).Trim();
        return f;
    }

    private void Save()
    {
        var f = BuildFilter();
        if (string.IsNullOrWhiteSpace(f.Name)) { Status = "Give the filter a name."; return; }
        if (!f.HasAnyCriteria) { Status = "Add at least one match criterion."; return; }
        _save(f);
        Status = "Saved.";
    }

    private void Preview()
    {
        var f = BuildFilter();
        if (!f.HasAnyCriteria) { PreviewText = "Add a criterion first."; return; }

        Task.Run(() =>
        {
            int matched = 0, total = 0;
            var samples = new List<string>();
            try
            {
                using var conn = new ConnStore();
                var live = conn.GetConnections(null, null, 500);
                total = live.Count;
                foreach (var c in live)
                {
                    IPAddress.TryParse(c.RemoteAddress, out var ip);
                    var ctx = new MatchContext(
                        c.ProcessName, c.ExecutablePath, ip, c.RemotePort, c.LocalPort,
                        c.Protocol == ConnProtocol.Tcp, true, string.Empty, string.Empty, c.RemoteHost);
                    if (FilterMatcher.Matches(f, ctx))
                    {
                        matched++;
                        if (samples.Count < 6)
                            samples.Add($"{c.ProcessName}  ->  {(string.IsNullOrEmpty(c.RemoteHost) ? c.RemoteAddress : c.RemoteHost)}:{c.RemotePort}");
                    }
                }
            }
            catch { /* ignore */ }

            string text = total == 0
                ? "No recent connections to test against yet. Open some apps and try again."
                : $"{matched} of {total} recent connections match." +
                  (samples.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, samples) : string.Empty);

            Application.Current?.Dispatcher.Invoke(() => PreviewText = text);
        });
    }

    private async Task CreateRuleAsync(bool block)
    {
        var f = BuildFilter();
        if (string.IsNullOrWhiteSpace(f.Name)) { Status = "Give the filter a name first."; return; }
        if (!f.HasAnyCriteria) { Status = "Add at least one criterion first."; return; }
        _save(f); // ensure the filter is persisted before the rule references it

        var rule = new LimitRule
        {
            ExecutablePath = "filter:" + f.Id,
            FilterId = f.Id,
            DisplayName = f.Name,
            Name = f.Name,
            Enabled = true
        };

        if (block)
        {
            rule.Type = RuleType.Block;
            rule.UseTrafficShaping = false;
            rule.BlockMode = BlockMode.Deny;
        }
        else
        {
            rule.Type = RuleType.Limit;
            rule.UseTrafficShaping = true;
            rule.DownloadLimitBytesPerSec = 1024 * 1024; // 1 MB/s starting cap; edit on the Rules page
            rule.UploadLimitBytesPerSec = 1024 * 1024;
        }

        var result = await _ipc.SetRuleAsync(rule);
        Status = result.Success
            ? (block ? "Block rule created. See the Rules page." : "Limit rule created (1 MB/s) - tune it on the Rules page.")
            : "Could not create rule: " + result.Error;
    }

    private static List<string> SplitLines(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : text.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                  .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    private static List<string> SplitList(string? text, char sep) =>
        string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : text.Split(sep, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
}

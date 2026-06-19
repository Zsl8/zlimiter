using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using ZLimiter.Core.Models;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>
/// Backs the dashboard table. Reconciles each snapshot by PID (update-in-place) and
/// keeps the list sorted: active-limited rows first, then rows using the internet,
/// then the rest. Also exposes the total PC up/down speed for the global card.
/// Editing is delegated to the in-app overlay via <see cref="EditRequested"/>.
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly Func<LimitRule, Task> _apply;
    private readonly Func<string, Task> _clear;
    private readonly Dictionary<int, ProcessRowViewModel> _byPid = new();

    private HashSet<int> _lastLimited = new();
    private HashSet<int> _lastActive = new();
    private int _lastCount = -1;

    private long _globalDown;
    private long _globalUp;

    public ObservableCollection<ProcessRowViewModel> Processes { get; } = new();
    public ICollectionView ProcessView { get; }

    /// <summary>Raised when a row asks to open the in-app edit overlay (handled by MainViewModel).</summary>
    public event Action<ProcessRowViewModel, RuleType?>? EditRequested;

    public DashboardViewModel(Func<LimitRule, Task> apply, Func<string, Task> clear)
    {
        _apply = apply;
        _clear = clear;

        ProcessView = CollectionViewSource.GetDefaultView(Processes);
        ProcessView.Filter = FilterRow;
        if (ProcessView is ListCollectionView lcv)
            lcv.CustomSort = new RowComparer();

        // The global card follows the unit preference (single long-lived instance).
        UnitPreferences.Changed += OnUnitChanged;
    }

    public Task ApplyRuleAsync(LimitRule rule) => _apply(rule);
    public Task ClearRuleAsync(string executablePath) => _clear(executablePath);

    /// <summary>Total PC download speed (sum of all monitored processes), formatted.</summary>
    public string GlobalDownloadText => SpeedFormatter.Rate(_globalDown);
    /// <summary>Total PC upload speed (sum of all monitored processes), formatted.</summary>
    public string GlobalUploadText => SpeedFormatter.Rate(_globalUp);

    // --- Dashboard summary cards (derived live from the visible rows) ---------
    private int _activeRules;
    /// <summary>Apps with an active rule (limit / block / allow / ask) currently running.</summary>
    public int ActiveRulesCount { get => _activeRules; private set => SetProperty(ref _activeRules, value); }

    private int _blockedApps;
    /// <summary>Apps currently denied internet (block rule) and running.</summary>
    public int BlockedAppsCount { get => _blockedApps; private set => SetProperty(ref _blockedApps, value); }

    private int _activeApps;
    /// <summary>Apps using the network right now.</summary>
    public int ActiveAppsCount { get => _activeApps; private set => SetProperty(ref _activeApps, value); }

    private long _sessionTotal;
    /// <summary>Total bytes (down + up) across all apps since the engine started, formatted.</summary>
    public string SessionTotalText => SpeedFormatter.Size(_sessionTotal);

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) ProcessView.Refresh(); }
    }

    private bool _onlyActive;
    public bool OnlyActive
    {
        get => _onlyActive;
        set { if (SetProperty(ref _onlyActive, value)) ProcessView.Refresh(); }
    }

    private bool _isConnected;
    public bool IsConnected { get => _isConnected; set => SetProperty(ref _isConnected, value); }

    private ProcessRowViewModel? _selectedProcess;
    /// <summary>The dashboard row the user has selected (drives selected-app hotkeys).</summary>
    public ProcessRowViewModel? SelectedProcess { get => _selectedProcess; set => SetProperty(ref _selectedProcess, value); }

    private void OnUnitChanged()
    {
        OnPropertyChanged(nameof(GlobalDownloadText));
        OnPropertyChanged(nameof(GlobalUploadText));
    }

    private bool FilterRow(object o)
    {
        if (o is not ProcessRowViewModel row) return false;
        if (OnlyActive && !row.IsActive && !row.HasLimitText) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;

        string q = SearchText.Trim();
        return row.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || row.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || row.Pid.ToString().Contains(q);
    }

    /// <summary>Merges a fresh snapshot into the visible rows, re-sorts, updates the global card.</summary>
    public void Update(IReadOnlyList<ProcessNetInfo> snapshot)
    {
        var seen = new HashSet<int>(snapshot.Count);

        foreach (var info in snapshot)
        {
            seen.Add(info.Pid);
            if (_byPid.TryGetValue(info.Pid, out var row))
                row.UpdateLiveStats(info);
            else
            {
                row = new ProcessRowViewModel(info, (r, t) => EditRequested?.Invoke(r, t), ApplyRuleAsync, ClearRuleAsync);
                _byPid[info.Pid] = row;
                Processes.Add(row);
            }
        }

        for (int i = Processes.Count - 1; i >= 0; i--)
        {
            var row = Processes[i];
            if (!seen.Contains(row.Pid))
            {
                row.Dispose();
                Processes.RemoveAt(i);
                _byPid.Remove(row.Pid);
            }
        }

        // Global PC speed = sum of all monitored per-process speeds.
        long gd = 0, gu = 0, total = 0;
        int rules = 0, blocked = 0, active = 0;
        var curLimited = new HashSet<int>();
        var curActive = new HashSet<int>();
        foreach (var row in Processes)
        {
            gd += row.DownloadSpeed;
            gu += row.UploadSpeed;
            total += row.TotalDownloaded + row.TotalUploaded;
            if (row.HasBadge) rules++;
            if (row.BadgeKind == "block") blocked++;
            if (row.IsActive) active++;
            if (row.IsLimited) curLimited.Add(row.Pid);
            if (row.IsActive) curActive.Add(row.Pid);
        }
        if (gd != _globalDown) { _globalDown = gd; OnPropertyChanged(nameof(GlobalDownloadText)); }
        if (gu != _globalUp) { _globalUp = gu; OnPropertyChanged(nameof(GlobalUploadText)); }
        if (total != _sessionTotal) { _sessionTotal = total; OnPropertyChanged(nameof(SessionTotalText)); }
        ActiveRulesCount = rules;
        BlockedAppsCount = blocked;
        ActiveAppsCount = active;

        if (Processes.Count != _lastCount
            || !curLimited.SetEquals(_lastLimited)
            || !curActive.SetEquals(_lastActive))
        {
            _lastCount = Processes.Count;
            _lastLimited = curLimited;
            _lastActive = curActive;
            ProcessView.Refresh();
        }
    }

    /// <summary>Sort: limited first, then internet-active, then by speed, then name.</summary>
    private sealed class RowComparer : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not ProcessRowViewModel a || y is not ProcessRowViewModel b) return 0;

            int byLimit = (b.IsLimited ? 1 : 0) - (a.IsLimited ? 1 : 0);
            if (byLimit != 0) return byLimit;

            int byActive = (b.IsActive ? 1 : 0) - (a.IsActive ? 1 : 0);
            if (byActive != 0) return byActive;

            long sa = a.DownloadSpeed + a.UploadSpeed;
            long sb = b.DownloadSpeed + b.UploadSpeed;
            if (sa != sb) return sb.CompareTo(sa);

            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        }
    }
}

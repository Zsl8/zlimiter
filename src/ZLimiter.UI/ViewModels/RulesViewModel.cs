using System.IO;
using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Models;
using ZLimiter.Core.Scheduling;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>Lists every persisted rule and allows editing, removing, or toggling them.</summary>
public sealed class RulesViewModel : ObservableObject
{
    private readonly IpcClient _ipc;
    private readonly Action<LimitRule, ImageSource> _openEditor;

    public ObservableCollection<RuleItemViewModel> Rules { get; } = new();

    private bool _isEmpty = true;
    public bool IsEmpty { get => _isEmpty; set => SetProperty(ref _isEmpty, value); }

    public AsyncRelayCommand RefreshCommand { get; }

    public RulesViewModel(IpcClient ipc, Action<LimitRule, ImageSource> openEditor)
    {
        _ipc = ipc;
        _openEditor = openEditor;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
    }

    public async Task RefreshAsync()
    {
        var rules = await _ipc.GetRulesAsync();

        foreach (var old in Rules) old.Dispose();
        Rules.Clear();

        foreach (var r in rules.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase))
            Rules.Add(new RuleItemViewModel(r, _ipc, RefreshAsync, _openEditor));

        IsEmpty = Rules.Count == 0;
    }
}

/// <summary>One saved rule with edit/remove/toggle actions; follows the unit preference.</summary>
public sealed class RuleItemViewModel : ObservableObject, IDisposable
{
    private readonly IpcClient _ipc;
    private readonly Func<Task> _refresh;
    private readonly LimitRule _rule;
    private readonly Action<LimitRule, ImageSource> _openEditor;

    public RuleItemViewModel(LimitRule rule, IpcClient ipc, Func<Task> refresh, Action<LimitRule, ImageSource> openEditor)
    {
        _rule = rule;
        _ipc = ipc;
        _refresh = refresh;
        _openEditor = openEditor;
        Icon = ProcessIconExtractor.GetIcon(rule.ExecutablePath);

        RemoveCommand = new AsyncRelayCommand(RemoveAsync);
        EditCommand = new RelayCommand(() => _openEditor(_rule, Icon));
        DuplicateCommand = new RelayCommand(() => _openEditor(MakeCopy(), Icon));
        UnitPreferences.Changed += OnUnitChanged;
    }

    public ImageSource Icon { get; }

    private string RealName => string.IsNullOrWhiteSpace(_rule.DisplayName)
        ? Path.GetFileName(_rule.ExecutablePath) : _rule.DisplayName;

    public string DisplayName => string.IsNullOrWhiteSpace(_rule.Nickname) ? RealName : _rule.Nickname;

    public string Secondary => string.IsNullOrWhiteSpace(_rule.Nickname)
        ? _rule.ExecutablePath
        : RealName + "   -   " + _rule.ExecutablePath;

    public string Summary
    {
        get
        {
            if (_rule.IsBlockRule)
                return _rule.BlockMode switch
                {
                    BlockMode.Deny => "Blocked",
                    BlockMode.Allow => "Allowed",
                    _ => "Ask on connect"
                };
            if (_rule.Unlimited || (_rule.DownloadLimitBytesPerSec == 0 && _rule.UploadLimitBytesPerSec == 0))
                return "No cap";
            string d = _rule.DownloadLimitBytesPerSec > 0 ? "Down " + SpeedFormatter.Rate(_rule.DownloadLimitBytesPerSec) : "Down unlimited";
            string u = _rule.UploadLimitBytesPerSec > 0 ? "Up " + SpeedFormatter.Rate(_rule.UploadLimitBytesPerSec) : "Up unlimited";
            return d + "     " + u;
        }
    }

    public bool Enabled
    {
        get => _rule.Enabled;
        set
        {
            if (value == _rule.Enabled) return;
            _rule.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsDisabled));
            _ = SaveAsync();
        }
    }

    /// <summary>True when the rule is saved but not enforced - drives the "DISABLED" badge + dimming.</summary>
    public bool IsDisabled => !_rule.Enabled;

    public string StatusText => _rule.Enabled ? "Active" : "Disabled";

    public string TypeText => _rule.Type switch
    {
        RuleType.Block => _rule.BlockMode == BlockMode.Allow ? "Allow" : _rule.BlockMode == BlockMode.Ask ? "Ask" : "Block",
        RuleType.Quota => "Quota",
        RuleType.Priority => "Priority",
        RuleType.Ignore => "Ignore",
        _ => _rule.IsBlockRule ? "Block" : "Limit"
    };

    public bool HasSchedule => _rule.Schedule is { Enabled: true };

    public string ScheduleText
    {
        get
        {
            var s = _rule.Schedule;
            if (s is null || !s.Enabled) return string.Empty;
            string days = s.DaysOfWeek.Count == 0
                ? "every day"
                : string.Join(",", s.DaysOfWeek.OrderBy(d => d).Select(DayAbbrev));
            return $"{s.StartTime}-{s.EndTime}, {days}";
        }
    }

    public string ScheduleActiveText
    {
        get
        {
            if (_rule.Schedule is not { Enabled: true }) return string.Empty;
            return RuleScheduler.IsActive(_rule.Schedule, DateTimeOffset.Now) ? "active now" : "paused by schedule";
        }
    }

    public string NextText
    {
        get
        {
            var nt = RuleScheduler.NextTransition(_rule.Schedule, DateTimeOffset.Now);
            if (nt is not { } x) return string.Empty;
            return (x.BecomesActive ? "activates " : "pauses ") + x.Time.ToString("ddd HH:mm");
        }
    }

    private static string DayAbbrev(int d) => d switch
    {
        0 => "Sun", 1 => "Mon", 2 => "Tue", 3 => "Wed", 4 => "Thu", 5 => "Fri", 6 => "Sat", _ => "?"
    };

    private LimitRule MakeCopy()
    {
        var c = _rule.Clone();
        c.Name = (string.IsNullOrWhiteSpace(_rule.Name) ? RealName : _rule.Name) + " (copy)";
        c.CreatedUtc = default;
        c.ModifiedUtc = default;
        return c;
    }

    public AsyncRelayCommand RemoveCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DuplicateCommand { get; }

    private void OnUnitChanged() => OnPropertyChanged(nameof(Summary));

    private async Task SaveAsync()
    {
        UiLog.Info($"Rule {(_rule.Enabled ? "ENABLED" : "DISABLED")} from Rules tab: '{_rule.Name}' ({_rule.ExecutablePath}).");
        var result = await _ipc.SetRuleAsync(_rule);
        if (!result.Success)
        {
            // The toggle didn't reach the engine - revert the UI so it can't claim a state the
            // service never accepted, and record why.
            UiLog.Warn($"Failed to update rule enabled-state for '{_rule.Name}': {result.Error}");
            _rule.Enabled = !_rule.Enabled;
            OnPropertyChanged(nameof(Enabled));
            OnPropertyChanged(nameof(IsDisabled));
        }
        else
        {
            UiLog.Info($"Engine accepted enabled={_rule.Enabled} for '{_rule.Name}'.");
        }
        OnPropertyChanged(nameof(StatusText));
    }

    private async Task RemoveAsync()
    {
        await _ipc.RemoveRuleAsync(_rule.ExecutablePath);
        await _refresh();
    }

    public void Dispose() => UnitPreferences.Changed -= OnUnitChanged;
}

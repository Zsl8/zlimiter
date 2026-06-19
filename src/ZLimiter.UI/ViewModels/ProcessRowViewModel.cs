using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Models;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>
/// One dashboard row: live stats, current-rule badge, and quick actions. Editing opens
/// the in-app overlay (<see cref="EditCommand"/>); Block/Allow/Remove apply instantly.
/// Text follows the unit preference; flags drive sorting/highlighting.
/// </summary>
public sealed class ProcessRowViewModel : ObservableObject, IDisposable
{
    private readonly Action<ProcessRowViewModel, RuleType?> _requestEdit;
    private readonly Func<LimitRule, Task> _quickApply;
    private readonly Func<string, Task> _quickClear;
    private string _friendlyName;
    private string _serviceNames = string.Empty;

    public ProcessRowViewModel(ProcessNetInfo info, Action<ProcessRowViewModel, RuleType?> requestEdit,
        Func<LimitRule, Task> quickApply, Func<string, Task> quickClear)
    {
        _requestEdit = requestEdit;
        _quickApply = quickApply;
        _quickClear = quickClear;

        Pid = info.Pid;
        ProcessName = info.ProcessName;
        ExecutablePath = info.ExecutablePath;
        _serviceNames = info.ServiceNames ?? string.Empty;
        _friendlyName = BuildFriendly(info.ProcessName, info.ExecutablePath, _serviceNames);
        Kind = string.IsNullOrEmpty(info.Kind) ? ClassifyKind(info.ProcessName, info.ExecutablePath) : info.Kind;
        Icon = ProcessIconExtractor.GetIcon(info.ExecutablePath);

        EditCommand = new RelayCommand(() => _requestEdit(this, null));
        LimitCommand = new RelayCommand(() => _requestEdit(this, RuleType.Limit));
        QuotaCommand = new RelayCommand(() => _requestEdit(this, RuleType.Quota));
        IgnoreCommand = new RelayCommand(() => _requestEdit(this, RuleType.Ignore));
        DuplicateCommand = new RelayCommand(() => _requestEdit(this, null));
        ViewInfoCommand = new RelayCommand(() => _requestEdit(this, null));
        BlockCommand = new AsyncRelayCommand(() => QuickBlock(BlockMode.Deny));
        AllowCommand = new AsyncRelayCommand(() => QuickBlock(BlockMode.Allow));
        AskCommand = new AsyncRelayCommand(() => QuickBlock(BlockMode.Ask));
        RemoveRuleCommand = new AsyncRelayCommand(() => _quickClear(ExecutablePath));

        UpdateLiveStats(info);
        UnitPreferences.Changed += OnUnitChanged;
    }

    public int Pid { get; }
    public string ProcessName { get; }
    public string ExecutablePath { get; }
    public ImageSource Icon { get; }

    /// <summary>"Store app", "Service host" or empty - a best-effort identity hint.</summary>
    public string Kind { get; }
    public bool HasKind => Kind.Length > 0;

    public LimitRule? CurrentRule { get; private set; }

    public RelayCommand EditCommand { get; }
    public RelayCommand LimitCommand { get; }
    public RelayCommand QuotaCommand { get; }
    public RelayCommand IgnoreCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand ViewInfoCommand { get; }
    public AsyncRelayCommand BlockCommand { get; }
    public AsyncRelayCommand AllowCommand { get; }
    public AsyncRelayCommand AskCommand { get; }
    public AsyncRelayCommand RemoveRuleCommand { get; }

    private string _nickname = string.Empty;

    public string DisplayName => string.IsNullOrWhiteSpace(_nickname) ? _friendlyName : _nickname;

    public string SecondaryText
    {
        get
        {
            string path = string.IsNullOrWhiteSpace(ExecutablePath) ? "(path unavailable)" : ExecutablePath;
            return $"{ProcessName}  -  PID {Pid}  -  {path}";
        }
    }

    private long _downloadSpeed;
    public long DownloadSpeed
    {
        get => _downloadSpeed;
        private set { if (SetProperty(ref _downloadSpeed, value)) OnPropertyChanged(nameof(DownloadSpeedText)); }
    }
    public string DownloadSpeedText => SpeedFormatter.Rate(_downloadSpeed);

    private long _uploadSpeed;
    public long UploadSpeed
    {
        get => _uploadSpeed;
        private set { if (SetProperty(ref _uploadSpeed, value)) OnPropertyChanged(nameof(UploadSpeedText)); }
    }
    public string UploadSpeedText => SpeedFormatter.Rate(_uploadSpeed);

    private long _totalDownloaded;
    public long TotalDownloaded
    {
        get => _totalDownloaded;
        private set { if (SetProperty(ref _totalDownloaded, value)) OnPropertyChanged(nameof(TotalDownloadedText)); }
    }
    public string TotalDownloadedText => SpeedFormatter.Size(_totalDownloaded);

    private long _totalUploaded;
    public long TotalUploaded
    {
        get => _totalUploaded;
        private set { if (SetProperty(ref _totalUploaded, value)) OnPropertyChanged(nameof(TotalUploadedText)); }
    }
    public string TotalUploadedText => SpeedFormatter.Size(_totalUploaded);

    private bool _isActive;
    public bool IsActive { get => _isActive; private set => SetProperty(ref _isActive, value); }

    private string _currentRuleText = "No rule";
    public string CurrentRuleText
    {
        get => _currentRuleText;
        private set => SetProperty(ref _currentRuleText, value);
    }

    // --- Badge / enforcement (Blocked / Allowed / Ask / Limited) --------------
    private string _badgeKind = "";          // block | allow | ask | limit | ""
    public string BadgeKind { get => _badgeKind; private set { if (SetProperty(ref _badgeKind, value)) OnPropertyChanged(nameof(HasBadge)); } }
    public bool HasBadge => _badgeKind.Length > 0;

    private string _badgeText = "";
    public string BadgeText { get => _badgeText; private set => SetProperty(ref _badgeText, value); }

    /// <summary>True when an ENFORCED rule (Deny block or a cap) applies - drives pin + highlight.</summary>
    private bool _isEnforced;
    public bool IsEnforced { get => _isEnforced; private set { if (SetProperty(ref _isEnforced, value)) { OnPropertyChanged(nameof(HasLimitText)); OnPropertyChanged(nameof(IsLimited)); } } }
    public bool HasLimitText => _isEnforced;   // kept name for the row-highlight binding
    public bool IsLimited => _isEnforced;      // kept name for the sort comparer

    public void UpdateLiveStats(ProcessNetInfo info)
    {
        DownloadSpeed = info.DownloadBytesPerSec;
        UploadSpeed = info.UploadBytesPerSec;
        TotalDownloaded = info.TotalDownloaded;
        TotalUploaded = info.TotalUploaded;
        IsActive = info.IsActive;
        CurrentRule = info.ActiveRule;

        string newNick = info.ActiveRule?.Nickname ?? string.Empty;
        if (newNick != _nickname)
        {
            _nickname = newNick;
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(SecondaryText));
        }

        string svc = info.ServiceNames ?? string.Empty;
        if (svc != _serviceNames)
        {
            _serviceNames = svc;
            _friendlyName = BuildFriendly(ProcessName, ExecutablePath, svc);
            OnPropertyChanged(nameof(DisplayName));
        }

        ApplyRuleVisuals(info.ActiveRule);
    }

    private void OnUnitChanged()
    {
        OnPropertyChanged(nameof(DownloadSpeedText));
        OnPropertyChanged(nameof(UploadSpeedText));
        ApplyRuleVisuals(CurrentRule);
    }

    private void ApplyRuleVisuals(LimitRule? rule)
    {
        CurrentRuleText = DescribeRule(rule);

        if (rule is null || !rule.Enabled || rule.Unlimited)
        {
            BadgeKind = ""; BadgeText = ""; IsEnforced = false; return;
        }

        if (rule.IsBlockRule)
        {
            switch (rule.BlockMode)
            {
                case BlockMode.Deny: BadgeKind = "block"; BadgeText = "BLOCKED"; IsEnforced = true; break;
                case BlockMode.Allow: BadgeKind = "allow"; BadgeText = "ALLOWED"; IsEnforced = false; break;
                default: BadgeKind = "ask"; BadgeText = "ASK"; IsEnforced = false; break;
            }
            return;
        }

        bool hasCap = rule.DownloadLimitBytesPerSec > 0 || rule.UploadLimitBytesPerSec > 0;
        if (hasCap) { BadgeKind = "limit"; BadgeText = "LIMITED"; IsEnforced = true; }
        else { BadgeKind = ""; BadgeText = ""; IsEnforced = false; }
    }

    private static string DescribeRule(LimitRule? rule)
    {
        if (rule is null || !rule.Enabled || rule.Unlimited) return "No rule";
        if (rule.IsBlockRule)
            return rule.BlockMode switch
            {
                BlockMode.Deny => "Blocked",
                BlockMode.Allow => "Allowed",
                _ => "Ask on connect"
            };

        bool hasDown = rule.DownloadLimitBytesPerSec > 0;
        bool hasUp = rule.UploadLimitBytesPerSec > 0;
        if (!hasDown && !hasUp) return "No rule";
        string d = hasDown ? "Down " + SpeedFormatter.Rate(rule.DownloadLimitBytesPerSec) : "Down unlimited";
        string u = hasUp ? "Up " + SpeedFormatter.Rate(rule.UploadLimitBytesPerSec) : "Up unlimited";
        return d + "    " + u;
    }

    private Task QuickBlock(BlockMode mode)
    {
        var rule = CurrentRule?.Clone() ?? new LimitRule();
        rule.ExecutablePath = ExecutablePath;
        if (string.IsNullOrWhiteSpace(rule.DisplayName)) rule.DisplayName = ProcessName;
        if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = ProcessName;
        rule.Type = RuleType.Block;
        rule.UseTrafficShaping = false;
        rule.BlockMode = mode;
        rule.Enabled = true;
        rule.Unlimited = false;
        return _quickApply(rule);
    }

    // --- Best-effort identity (display only; never used for matching) ---------
    private static string BuildFriendly(string processName, string path, string serviceNames) =>
        !string.IsNullOrWhiteSpace(serviceNames) ? serviceNames : FriendlyName(processName, path);

    private static string FriendlyName(string processName, string path)
    {
        const string marker = @"\WindowsApps\";
        int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string rest = path.Substring(idx + marker.Length);
            string pkg = rest.Split('\\')[0];
            string namePart = pkg.Split('_')[0];
            int dot = namePart.LastIndexOf('.');
            string app = dot >= 0 ? namePart.Substring(dot + 1) : namePart;
            if (!string.IsNullOrWhiteSpace(app)) return app;
        }
        if (string.Equals(processName, "svchost", StringComparison.OrdinalIgnoreCase))
            return "Windows service host";
        return processName;
    }

    private static string ClassifyKind(string processName, string path)
    {
        if (path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) return "Store app";
        if (string.Equals(processName, "svchost", StringComparison.OrdinalIgnoreCase)) return "Service host";
        return string.Empty;
    }

    public void Dispose() => UnitPreferences.Changed -= OnUnitChanged;
}

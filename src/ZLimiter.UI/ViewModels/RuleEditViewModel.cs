using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Diagnostics;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>
/// Backs the in-app rule-edit overlay. Supports all five rule types (Limit, Block,
/// Quota, Priority, Ignore), a target (this app / a saved filter / global), an optional
/// schedule (time of day, days of week, date range), and created/modified timestamps.
/// Speeds are entered in the user's unit system; storage is always bytes/second.
/// </summary>
public sealed class RuleEditViewModel : ObservableObject
{
    private readonly LimitRule? _existing;

    /// <summary>
    /// Persists the rule. Returns null on success, or a human-readable error message on
    /// failure so the editor can stay open and show what went wrong (never silent).
    /// </summary>
    private readonly Func<LimitRule, Task<string?>> _save;
    private readonly Action _cancel;
    private bool _suppressConvert;

    public RuleEditViewModel(ProcessRowViewModel row, Func<LimitRule, Task<string?>> save, Action cancel, RuleType? initialType = null)
        : this(row.ProcessName, row.ExecutablePath, row.Icon, row.CurrentRule, save, cancel, initialType) { }

    public RuleEditViewModel(string processName, string executablePath, ImageSource icon,
        LimitRule? existing, Func<LimitRule, Task<string?>> save, Action cancel, RuleType? initialType = null)
    {
        AppName = string.IsNullOrWhiteSpace(processName) ? "Application" : processName;
        ExecutablePath = executablePath;
        Icon = icon;
        _existing = existing;
        _save = save;
        _cancel = cancel;

        var system = UnitPreferences.System;
        Units = SpeedUnits.For(system);
        UnitSystemLabel = system == SpeedUnitSystem.Bits ? "bits per second" : "bytes per second";
        _downloadUnit = SpeedUnits.DefaultEditUnit(system);
        _uploadUnit = SpeedUnits.DefaultEditUnit(system);

        if (existing is { } r)
        {
            _enabled = r.Enabled;
            _nickname = r.Nickname ?? string.Empty;
            _name = string.IsNullOrWhiteSpace(r.Name) ? (r.DisplayName ?? string.Empty) : r.Name;
            _notes = r.Notes ?? string.Empty;
            _selectedTypeIndex = r.Type switch
            {
                RuleType.Block => 1,
                RuleType.Quota => 2,
                RuleType.Priority => 3,
                RuleType.Ignore => 4,
                _ => r.IsBlockRule ? 1 : 0
            };
            _selectedBlockModeIndex = r.BlockMode switch { BlockMode.Allow => 1, BlockMode.Ask => 2, _ => 0 };
            if (r.Type == RuleType.Limit && !r.IsBlockRule)
            {
                LoadDirection(r.DownloadLimitBytesPerSec, system, isDownload: true);
                LoadDirection(r.UploadLimitBytesPerSec, system, isDownload: false);
            }
            else { _downloadUnlimited = true; _uploadUnlimited = true; }

            // Target
            if (r.ExecutablePath.StartsWith("global:", StringComparison.OrdinalIgnoreCase)) _selectedTargetIndex = 2;
            else if (r.ExecutablePath.StartsWith("filter:", StringComparison.OrdinalIgnoreCase)) _selectedTargetIndex = 1;
            else _selectedTargetIndex = 0;

            // Quota
            if (r.QuotaBytes > 0)
            {
                if (r.QuotaBytes >= 1024L * 1024 * 1024) { _quotaUnitIndex = 1; _quotaAmountText = TrimNumber(r.QuotaBytes / (1024.0 * 1024 * 1024)); }
                else { _quotaUnitIndex = 0; _quotaAmountText = TrimNumber(r.QuotaBytes / (1024.0 * 1024)); }
            }
            _quotaPeriodIndex = r.QuotaPeriodDays switch { 7 => 1, 30 => 2, _ => 0 };

            _priorityText = r.Order.ToString(CultureInfo.InvariantCulture);

            // Schedule
            if (r.Schedule is { } sc)
            {
                _scheduleEnabled = sc.Enabled;
                _scheduleStart = sc.StartTime;
                _scheduleEnd = sc.EndTime;
                _scheduleStartDate = sc.StartDate;
                _scheduleEndDate = sc.EndDate;
                _daySun = sc.DaysOfWeek.Contains(0); _dayMon = sc.DaysOfWeek.Contains(1);
                _dayTue = sc.DaysOfWeek.Contains(2); _dayWed = sc.DaysOfWeek.Contains(3);
                _dayThu = sc.DaysOfWeek.Contains(4); _dayFri = sc.DaysOfWeek.Contains(5);
                _daySat = sc.DaysOfWeek.Contains(6);
            }

            _ignoreStats = r.IgnoreScope.HasFlag(IgnoreScope.Stats);
            _ignoreEnforcement = r.IgnoreScope.HasFlag(IgnoreScope.Enforcement);
            _ignoreQuotas = r.IgnoreScope.HasFlag(IgnoreScope.Quotas);
            _ignoreLogs = r.IgnoreScope.HasFlag(IgnoreScope.Logs);

            CreatedText = r.CreatedUtc == default ? "-" : r.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            ModifiedText = r.ModifiedUtc == default ? "-" : r.ModifiedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        }
        else
        {
            // New rule: keep it enabled, and start with the download field ACTIVE (not
            // "Unlimited") so the user can immediately type a cap. Defaulting both
            // directions to Unlimited produced a rule with no caps that the engine
            // correctly ignored - the app looked like "adding a rule did nothing".
            _enabled = true;
            _downloadUnlimited = false;
            _uploadUnlimited = true;
            _name = AppName;
            CreatedText = "(new rule)";
            ModifiedText = "-";
        }

        if (initialType is { } it)
            _selectedTypeIndex = it switch { RuleType.Block => 1, RuleType.Quota => 2, RuleType.Priority => 3, RuleType.Ignore => 4, _ => 0 };

        LoadFilterScopes(existing);

        var appSettings = new RuleStore().LoadSettings();
        _vtEnabled = appSettings.VirusTotalEnabled;
        _vtKey = appSettings.VirusTotalApiKey ?? string.Empty;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
        CancelCommand = new RelayCommand(() => _cancel());
        CheckVirusTotalCommand = new AsyncRelayCommand(CheckVirusTotalAsync, () => CanCheckVirusTotal);
        OpenVtLinkCommand = new RelayCommand(OpenVtLink, () => !string.IsNullOrEmpty(_vtLink));

        Validate();
    }

    public string AppName { get; }
    public string ExecutablePath { get; }
    public ImageSource Icon { get; }
    public string UnitSystemLabel { get; }
    public SpeedUnit[] Units { get; }
    public string CreatedText { get; } = "-";
    public string ModifiedText { get; } = "-";

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }

    public string[] RuleTypeOptions { get; } =
        { "Limit speed", "Block / Allow", "Quota (data cap)", "Priority (advisory)", "Ignore (never limit)" };
    public string[] BlockModeOptions { get; } =
        { "Deny - block internet access", "Allow - explicitly allow", "Ask - prompt on connect (preview)" };
    public string[] TargetOptions { get; } = { "This application", "A saved filter", "Global (all traffic)" };
    public string[] QuotaUnits { get; } = { "MB", "GB" };
    public string[] QuotaPeriodOptions { get; } = { "Per day", "Per week", "Per month" };

    // ---- Target -------------------------------------------------------------
    private int _selectedTargetIndex;
    public int SelectedTargetIndex
    {
        get => _selectedTargetIndex;
        set
        {
            if (!SetProperty(ref _selectedTargetIndex, value)) return;
            OnPropertyChanged(nameof(IsAppTarget));
            OnPropertyChanged(nameof(IsFilterTarget));
            OnPropertyChanged(nameof(ShowFilterPicker));
            Validate();
        }
    }
    public bool IsAppTarget => _selectedTargetIndex == 0;
    public bool IsFilterTarget => _selectedTargetIndex == 1;
    public bool ShowFilterPicker => _selectedTargetIndex == 0 || _selectedTargetIndex == 1;

    public List<string> FilterScopeOptions { get; } = new();
    private readonly List<string?> _filterScopeIds = new();
    private int _selectedFilterScopeIndex;
    public int SelectedFilterScopeIndex { get => _selectedFilterScopeIndex; set { if (SetProperty(ref _selectedFilterScopeIndex, value)) Validate(); } }

    private void LoadFilterScopes(LimitRule? existing)
    {
        FilterScopeOptions.Add("Whole app (no filter)");
        _filterScopeIds.Add(null);
        foreach (var f in new FilterStore().LoadFilters().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            FilterScopeOptions.Add(string.IsNullOrWhiteSpace(f.Name) ? "(unnamed filter)" : f.Name);
            _filterScopeIds.Add(f.Id);
        }
        int idx = 0;
        if (!string.IsNullOrEmpty(existing?.FilterId))
        {
            int found = _filterScopeIds.FindIndex(id => id == existing!.FilterId);
            if (found > 0) idx = found;
        }
        _selectedFilterScopeIndex = idx;
    }

    // ---- Type ---------------------------------------------------------------
    private int _selectedTypeIndex;
    public int SelectedTypeIndex
    {
        get => _selectedTypeIndex;
        set
        {
            if (!SetProperty(ref _selectedTypeIndex, value)) return;
            OnPropertyChanged(nameof(IsLimitType));
            OnPropertyChanged(nameof(IsBlockType));
            OnPropertyChanged(nameof(IsQuotaType));
            OnPropertyChanged(nameof(IsPriorityType));
            OnPropertyChanged(nameof(IsIgnoreType));
            Validate();
        }
    }
    public bool IsLimitType => _selectedTypeIndex == 0;
    public bool IsBlockType => _selectedTypeIndex == 1;
    public bool IsQuotaType => _selectedTypeIndex == 2;
    public bool IsPriorityType => _selectedTypeIndex == 3;
    public bool IsIgnoreType => _selectedTypeIndex == 4;

    private bool _ignoreStats;
    public bool IgnoreStats { get => _ignoreStats; set => SetProperty(ref _ignoreStats, value); }
    private bool _ignoreEnforcement = true;
    public bool IgnoreEnforcement { get => _ignoreEnforcement; set => SetProperty(ref _ignoreEnforcement, value); }
    private bool _ignoreQuotas;
    public bool IgnoreQuotas { get => _ignoreQuotas; set => SetProperty(ref _ignoreQuotas, value); }
    private bool _ignoreLogs;
    public bool IgnoreLogs { get => _ignoreLogs; set => SetProperty(ref _ignoreLogs, value); }

    private int _selectedBlockModeIndex;
    public int SelectedBlockModeIndex { get => _selectedBlockModeIndex; set => SetProperty(ref _selectedBlockModeIndex, value); }

    private string _name = string.Empty;
    public string Name { get => _name; set => SetProperty(ref _name, value); }

    private string _notes = string.Empty;
    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }

    private string _nickname = string.Empty;
    public string Nickname { get => _nickname; set => SetProperty(ref _nickname, value); }

    // ---- Limit caps ---------------------------------------------------------
    private bool _downloadUnlimited;
    public bool DownloadUnlimited { get => _downloadUnlimited; set { if (SetProperty(ref _downloadUnlimited, value)) Validate(); } }
    private string _downloadText = string.Empty;
    public string DownloadText { get => _downloadText; set { if (SetProperty(ref _downloadText, value)) Validate(); } }
    private SpeedUnit _downloadUnit;
    public SpeedUnit DownloadUnit { get => _downloadUnit; set { var old = _downloadUnit; if (SetProperty(ref _downloadUnit, value)) { ConvertOnUnitChange(old, value, true); Validate(); } } }

    private bool _uploadUnlimited;
    public bool UploadUnlimited { get => _uploadUnlimited; set { if (SetProperty(ref _uploadUnlimited, value)) Validate(); } }
    private string _uploadText = string.Empty;
    public string UploadText { get => _uploadText; set { if (SetProperty(ref _uploadText, value)) Validate(); } }
    private SpeedUnit _uploadUnit;
    public SpeedUnit UploadUnit { get => _uploadUnit; set { var old = _uploadUnit; if (SetProperty(ref _uploadUnit, value)) { ConvertOnUnitChange(old, value, false); Validate(); } } }

    // ---- Quota --------------------------------------------------------------
    private string _quotaAmountText = string.Empty;
    public string QuotaAmountText { get => _quotaAmountText; set { if (SetProperty(ref _quotaAmountText, value)) Validate(); } }
    private int _quotaUnitIndex;
    public int QuotaUnitIndex { get => _quotaUnitIndex; set => SetProperty(ref _quotaUnitIndex, value); }
    private int _quotaPeriodIndex;
    public int QuotaPeriodIndex { get => _quotaPeriodIndex; set => SetProperty(ref _quotaPeriodIndex, value); }

    // ---- Priority -----------------------------------------------------------
    private string _priorityText = "5";
    public string PriorityText { get => _priorityText; set => SetProperty(ref _priorityText, value); }

    // ---- Schedule -----------------------------------------------------------
    private bool _scheduleEnabled;
    public bool ScheduleEnabled { get => _scheduleEnabled; set { if (SetProperty(ref _scheduleEnabled, value)) Validate(); } }
    private string _scheduleStart = "18:00";
    public string ScheduleStart { get => _scheduleStart; set { if (SetProperty(ref _scheduleStart, value)) Validate(); } }
    private string _scheduleEnd = "23:00";
    public string ScheduleEnd { get => _scheduleEnd; set { if (SetProperty(ref _scheduleEnd, value)) Validate(); } }
    private string _scheduleStartDate = string.Empty;
    public string ScheduleStartDate { get => _scheduleStartDate; set => SetProperty(ref _scheduleStartDate, value); }
    private string _scheduleEndDate = string.Empty;
    public string ScheduleEndDate { get => _scheduleEndDate; set => SetProperty(ref _scheduleEndDate, value); }

    private bool _daySun, _dayMon, _dayTue, _dayWed, _dayThu, _dayFri, _daySat;
    public bool DaySun { get => _daySun; set => SetProperty(ref _daySun, value); }
    public bool DayMon { get => _dayMon; set => SetProperty(ref _dayMon, value); }
    public bool DayTue { get => _dayTue; set => SetProperty(ref _dayTue, value); }
    public bool DayWed { get => _dayWed; set => SetProperty(ref _dayWed, value); }
    public bool DayThu { get => _dayThu; set => SetProperty(ref _dayThu, value); }
    public bool DayFri { get => _dayFri; set => SetProperty(ref _dayFri, value); }
    public bool DaySat { get => _daySat; set => SetProperty(ref _daySat, value); }

    private bool _enabled = true;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    private string? _error;
    public string? Error { get => _error; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(_error);

    private bool _canSave = true;
    public bool CanSave { get => _canSave; private set => SetProperty(ref _canSave, value); }

    private bool _isSaving;
    public bool IsSaving
    {
        get => _isSaving;
        private set { if (SetProperty(ref _isSaving, value)) SaveCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>
    /// Builds the rule and asks the host to persist it. On failure the editor stays open
    /// and shows the error (and it is written to the UI log) - the save is never silent.
    /// </summary>
    private async Task SaveAsync()
    {
        if (!CanSave || IsSaving) return;
        IsSaving = true;
        Error = null;
        try
        {
            LimitRule rule = BuildRule();
            UiLog.Info($"Rule create/edit requested: '{rule.Name}' path='{rule.ExecutablePath}' " +
                       $"type={rule.Type} down={rule.DownloadLimitBytesPerSec} up={rule.UploadLimitBytesPerSec} enabled={rule.Enabled}");
            string? error = await _save(rule);
            if (!string.IsNullOrEmpty(error))
            {
                Error = error;
                UiLog.Warn($"Rule save failed: '{rule.Name}' path='{rule.ExecutablePath}' -> {error}");
                // Keep the editor open so the user sees the problem and can retry.
            }
            // On success the host closes the editor.
        }
        catch (Exception ex)
        {
            Error = "Could not save the rule: " + ex.Message;
            UiLog.Error("Rule save threw: " + ex);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void LoadDirection(long bytesPerSec, SpeedUnitSystem system, bool isDownload)
    {
        if (bytesPerSec <= 0) { if (isDownload) _downloadUnlimited = true; else _uploadUnlimited = true; return; }
        var unit = SpeedUnits.BestDisplayUnit(bytesPerSec, system);
        string text = TrimNumber(SpeedFormatter.FromBytesPerSec(bytesPerSec, unit));
        if (isDownload) { _downloadUnit = unit; _downloadText = text; _downloadUnlimited = false; }
        else { _uploadUnit = unit; _uploadText = text; _uploadUnlimited = false; }
    }

    private void ConvertOnUnitChange(SpeedUnit? oldUnit, SpeedUnit newUnit, bool isDownload)
    {
        if (_suppressConvert || oldUnit is null || newUnit is null || oldUnit == newUnit) return;
        string text = isDownload ? _downloadText : _uploadText;
        bool unlimited = isDownload ? _downloadUnlimited : _uploadUnlimited;
        if (unlimited) return;
        if (TryParseValue(text, out double v))
        {
            string newText = TrimNumber(v * oldUnit.BytesPerUnit / newUnit.BytesPerUnit);
            _suppressConvert = true;
            if (isDownload) DownloadText = newText; else UploadText = newText;
            _suppressConvert = false;
        }
    }

    private void Validate()
    {
        string? err = null;
        if (IsLimitType)
        {
            if (!_downloadUnlimited && !TryParseValue(_downloadText, out _))
                err = "Enter a valid download limit (a positive number like 1.5).";
            else if (!_uploadUnlimited && !TryParseValue(_uploadText, out _))
                err = "Enter a valid upload limit (a positive number like 1.5).";
            // A "Limit" rule with both directions unlimited has no effect; guide the user
            // instead of silently saving a no-op rule that never gets enforced.
            else if (_downloadUnlimited && _uploadUnlimited)
                err = "Set at least one limit (download or upload), or choose a different rule type.";
            // Reject a positive value that rounds to 0 bytes/sec (e.g. a tiny bits/sec entry).
            else if (!_downloadUnlimited && TryParseValue(_downloadText, out double dv)
                     && SpeedFormatter.ToBytesPerSec(dv, _downloadUnit) <= 0)
                err = "The download limit is too small. Increase it or pick a smaller unit.";
            else if (!_uploadUnlimited && TryParseValue(_uploadText, out double uv)
                     && SpeedFormatter.ToBytesPerSec(uv, _uploadUnit) <= 0)
                err = "The upload limit is too small. Increase it or pick a smaller unit.";
        }
        else if (IsQuotaType)
        {
            if (!TryParseValue(_quotaAmountText, out double q) || q <= 0)
                err = "Enter a positive quota amount.";
        }

        if (err is null && IsFilterTarget && !(_selectedFilterScopeIndex > 0))
            err = "Choose a saved filter for this target (or create one on the Filters page).";

        if (err is null && _scheduleEnabled)
        {
            if (!IsTime(_scheduleStart) || !IsTime(_scheduleEnd))
                err = "Schedule times must be in HH:mm format (e.g. 18:00).";
        }

        Error = err;
        CanSave = err is null;
        SaveCommand.NotifyCanExecuteChanged();
    }

    private static bool IsTime(string? t) =>
        !string.IsNullOrWhiteSpace(t) &&
        TimeSpan.TryParseExact(t.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out _);

    private static bool TryParseValue(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string normalized = text.Trim().Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        return value >= 0 && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static string TrimNumber(double value) =>
        value >= 100 ? value.ToString("0", CultureInfo.InvariantCulture)
                     : value.ToString("0.####", CultureInfo.InvariantCulture);

    private List<int> CollectDays()
    {
        var days = new List<int>();
        if (_daySun) days.Add(0);
        if (_dayMon) days.Add(1);
        if (_dayTue) days.Add(2);
        if (_dayWed) days.Add(3);
        if (_dayThu) days.Add(4);
        if (_dayFri) days.Add(5);
        if (_daySat) days.Add(6);
        return days;
    }

    private long ComputeQuotaBytes()
    {
        if (!TryParseValue(_quotaAmountText, out double q) || q <= 0) return 0;
        double mult = _quotaUnitIndex == 1 ? 1024.0 * 1024 * 1024 : 1024.0 * 1024;
        return (long)(q * mult);
    }

    // ---- VirusTotal (app reputation, hash-only) -----------------------------
    private readonly bool _vtEnabled;
    private readonly string _vtKey = string.Empty;
    private readonly VirusTotalClient _vt = new();

    public AsyncRelayCommand CheckVirusTotalCommand { get; private set; } = null!;
    public RelayCommand OpenVtLinkCommand { get; private set; } = null!;

    /// <summary>The VirusTotal section is shown only when the feature is enabled in Settings.</summary>
    public bool ShowVirusTotal => _vtEnabled;

    /// <summary>Lookups only make sense for a real app path (not a filter/global rule).</summary>
    public bool CanCheckVirusTotal =>
        _vtEnabled && !string.IsNullOrWhiteSpace(_vtKey) &&
        !string.IsNullOrWhiteSpace(ExecutablePath) &&
        !ExecutablePath.StartsWith("filter:", StringComparison.OrdinalIgnoreCase) &&
        !ExecutablePath.StartsWith("global:", StringComparison.OrdinalIgnoreCase);

    private bool _vtBusy;
    public bool VtBusy { get => _vtBusy; private set => SetProperty(ref _vtBusy, value); }

    private bool _hasVtResult;
    public bool HasVtResult { get => _hasVtResult; private set => SetProperty(ref _hasVtResult, value); }

    private string _vtStatus = string.Empty;
    public string VtStatus { get => _vtStatus; private set => SetProperty(ref _vtStatus, value); }

    private string _vtDetail = string.Empty;
    public string VtDetail { get => _vtDetail; private set => SetProperty(ref _vtDetail, value); }

    private string _vtLink = string.Empty;
    public string VtLink { get => _vtLink; private set { if (SetProperty(ref _vtLink, value)) OpenVtLinkCommand.NotifyCanExecuteChanged(); } }

    private async Task CheckVirusTotalAsync()
    {
        VtBusy = true;
        HasVtResult = false;
        VtStatus = "Checking...";
        VtDetail = string.Empty;
        var r = await _vt.LookupHashAsync(_vtKey, ExecutablePath);
        VtStatus = r.Status;
        VtDetail = r.Ok
            ? (r.Ratio == "-" ? r.Message : $"Detections: {r.Ratio}    Last analysed: {r.LastAnalysis}.  {r.Message}")
            : r.Message;
        VtLink = r.Link;
        HasVtResult = true;
        VtBusy = false;
    }

    private void OpenVtLink()
    {
        try { Process.Start(new ProcessStartInfo(_vtLink) { UseShellExecute = true }); }
        catch { /* no browser available */ }
    }

    public LimitRule BuildRule()
    {
        var rule = _existing?.Clone() ?? new LimitRule();

        string? filterId = (_selectedFilterScopeIndex > 0 && _selectedFilterScopeIndex < _filterScopeIds.Count)
            ? _filterScopeIds[_selectedFilterScopeIndex] : null;

        if (_selectedTargetIndex == 2)
        {
            rule.ExecutablePath = (_existing?.ExecutablePath?.StartsWith("global:", StringComparison.OrdinalIgnoreCase) == true)
                ? _existing.ExecutablePath : "global:" + Guid.NewGuid().ToString("N");
            rule.FilterId = null;
        }
        else if (_selectedTargetIndex == 1)
        {
            rule.ExecutablePath = filterId is not null ? "filter:" + filterId : ExecutablePath;
            rule.FilterId = filterId;
        }
        else
        {
            rule.ExecutablePath = ExecutablePath;
            rule.FilterId = filterId;
        }

        if (string.IsNullOrWhiteSpace(rule.DisplayName)) rule.DisplayName = AppName;
        rule.Name = string.IsNullOrWhiteSpace(_name) ? AppName : _name.Trim();
        rule.Notes = (_notes ?? string.Empty).Trim();
        rule.Nickname = (_nickname ?? string.Empty).Trim();
        rule.Enabled = Enabled;
        rule.Unlimited = false;

        switch (_selectedTypeIndex)
        {
            case 1:
                rule.Type = RuleType.Block; rule.UseTrafficShaping = false;
                rule.BlockMode = _selectedBlockModeIndex switch { 1 => BlockMode.Allow, 2 => BlockMode.Ask, _ => BlockMode.Deny };
                rule.DownloadLimitBytesPerSec = 0; rule.UploadLimitBytesPerSec = 0;
                break;
            case 2:
                rule.Type = RuleType.Quota; rule.UseTrafficShaping = true; rule.BlockMode = BlockMode.Deny;
                rule.QuotaBytes = ComputeQuotaBytes();
                rule.QuotaPeriodDays = _quotaPeriodIndex switch { 1 => 7, 2 => 30, _ => 1 };
                rule.DownloadLimitBytesPerSec = 0; rule.UploadLimitBytesPerSec = 0;
                break;
            case 3:
                rule.Type = RuleType.Priority; rule.UseTrafficShaping = true; rule.BlockMode = BlockMode.Deny;
                rule.Order = int.TryParse((_priorityText ?? "5").Trim(), out int pr) ? pr : 5;
                break;
            case 4:
                rule.Type = RuleType.Ignore; rule.UseTrafficShaping = true; rule.BlockMode = BlockMode.Deny;
                rule.DownloadLimitBytesPerSec = 0; rule.UploadLimitBytesPerSec = 0;
                IgnoreScope sc = IgnoreScope.None;
                if (_ignoreStats) sc |= IgnoreScope.Stats;
                if (_ignoreEnforcement) sc |= IgnoreScope.Enforcement;
                if (_ignoreQuotas) sc |= IgnoreScope.Quotas;
                if (_ignoreLogs) sc |= IgnoreScope.Logs;
                rule.IgnoreScope = sc == IgnoreScope.None ? IgnoreScope.Enforcement : sc;
                break;
            default:
                rule.Type = RuleType.Limit; rule.UseTrafficShaping = true; rule.BlockMode = BlockMode.Deny;
                rule.DownloadLimitBytesPerSec = _downloadUnlimited || !TryParseValue(_downloadText, out double d) ? 0 : SpeedFormatter.ToBytesPerSec(d, _downloadUnit);
                rule.UploadLimitBytesPerSec = _uploadUnlimited || !TryParseValue(_uploadText, out double u) ? 0 : SpeedFormatter.ToBytesPerSec(u, _uploadUnit);
                break;
        }

        var days = CollectDays();
        if (_scheduleEnabled || days.Count > 0 || !string.IsNullOrWhiteSpace(_scheduleStartDate) || !string.IsNullOrWhiteSpace(_scheduleEndDate))
        {
            var sch = rule.Schedule ?? new RuleSchedule();
            sch.Enabled = _scheduleEnabled;
            sch.StartTime = (_scheduleStart ?? string.Empty).Trim();
            sch.EndTime = (_scheduleEnd ?? string.Empty).Trim();
            sch.DaysOfWeek = days;
            sch.StartDate = (_scheduleStartDate ?? string.Empty).Trim();
            sch.EndDate = (_scheduleEndDate ?? string.Empty).Trim();
            rule.Schedule = sch;
        }
        else
        {
            rule.Schedule = null;
        }

        if (rule.CreatedUtc == default) rule.CreatedUtc = DateTime.UtcNow;
        rule.ModifiedUtc = DateTime.UtcNow;
        return rule;
    }
}

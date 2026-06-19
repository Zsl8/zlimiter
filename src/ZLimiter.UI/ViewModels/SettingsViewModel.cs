using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>
/// Settings page: start-with-Windows, tray behavior, theme, speed units, connection
/// history retention, and rule reset. Each change is persisted to settings.json and
/// applied immediately.
/// </summary>
/// <summary>One editable hotkey binding row.</summary>
public sealed class HotkeyRow : ObservableObject
{
    public HotkeyAction Action { get; }
    public string Label { get; }
    private string _gesture;
    public string Gesture { get => _gesture; set => SetProperty(ref _gesture, value); }

    public HotkeyRow(HotkeyAction action, string label, string gesture)
    {
        Action = action;
        Label = label;
        _gesture = gesture;
    }
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly RuleStore _store;
    private readonly IpcClient _ipc;
    private readonly Action? _reloadHotkeys;
    private bool _loading;

    public AppSettings Settings { get; private set; }

    public SettingsViewModel(RuleStore store, IpcClient ipc, Action? reloadHotkeys = null)
    {
        _store = store;
        _ipc = ipc;
        _reloadHotkeys = reloadHotkeys;
        Settings = _store.LoadSettings();

        ResetRulesCommand = new AsyncRelayCommand(ResetRulesAsync);
        ClearHistoryCommand = new RelayCommand(ClearHistory);
        SaveHotkeysCommand = new RelayCommand(SaveHotkeys);

        _loading = true;
        _startWithWindows = StartupManager.IsEnabled();
        _minimizeToTray = Settings.MinimizeToTray;
        _startMinimized = Settings.StartMinimized;
        _isDarkTheme = Settings.Theme == AppTheme.Dark;
        _selectedSpeedModeIndex = Settings.SpeedUnitSystem == SpeedUnitSystem.Bits ? 1 : 0;
        _retentionDays = Settings.HistoryRetentionDays;
        _virusTotalEnabled = Settings.VirusTotalEnabled;
        _virusTotalApiKey = Settings.VirusTotalApiKey;
        _geoIpEnabled = Settings.GeoIpEnabled;
        _askModeEnabled = Settings.AskModeEnabled;
        _askTimeoutText = Settings.AskTimeoutSeconds.ToString();
        _askDefaultIndex = Settings.AskDefaultAllow ? 1 : 0;
        _loading = false;

        LoadHotkeys();
    }

    // ---- VirusTotal ---------------------------------------------------------
    private bool _virusTotalEnabled;
    public bool VirusTotalEnabled
    {
        get => _virusTotalEnabled;
        set { if (!SetProperty(ref _virusTotalEnabled, value) || _loading) return; Settings.VirusTotalEnabled = value; _store.SaveSettings(Settings); }
    }

    private string _virusTotalApiKey = string.Empty;
    public string VirusTotalApiKey
    {
        get => _virusTotalApiKey;
        set { if (!SetProperty(ref _virusTotalApiKey, value) || _loading) return; Settings.VirusTotalApiKey = (value ?? string.Empty).Trim(); _store.SaveSettings(Settings); }
    }

    // ---- GeoIP --------------------------------------------------------------
    private bool _geoIpEnabled;
    public bool GeoIpEnabled
    {
        get => _geoIpEnabled;
        set { if (!SetProperty(ref _geoIpEnabled, value) || _loading) return; Settings.GeoIpEnabled = value; _store.SaveSettings(Settings); }
    }

    // ---- Ask mode (interactive firewall) ------------------------------------
    private bool _askModeEnabled;
    public bool AskModeEnabled
    {
        get => _askModeEnabled;
        set { if (!SetProperty(ref _askModeEnabled, value) || _loading) return; Settings.AskModeEnabled = value; _store.SaveSettings(Settings); }
    }

    private string _askTimeoutText = "20";
    public string AskTimeoutText
    {
        get => _askTimeoutText;
        set
        {
            if (!SetProperty(ref _askTimeoutText, value) || _loading) return;
            if (int.TryParse((value ?? string.Empty).Trim(), out int t) && t >= 3 && t <= 300)
            {
                Settings.AskTimeoutSeconds = t;
                _store.SaveSettings(Settings);
            }
        }
    }

    public string[] AskDefaultOptions { get; } = { "Block (deny)", "Allow" };
    private int _askDefaultIndex;
    public int AskDefaultIndex
    {
        get => _askDefaultIndex;
        set { if (!SetProperty(ref _askDefaultIndex, value) || _loading) return; Settings.AskDefaultAllow = value == 1; _store.SaveSettings(Settings); }
    }

    // ---- Hotkeys ------------------------------------------------------------
    public ObservableCollection<HotkeyRow> Hotkeys { get; } = new();
    public RelayCommand SaveHotkeysCommand { get; }

    private string _hotkeyStatus = string.Empty;
    public string HotkeyStatus { get => _hotkeyStatus; private set => SetProperty(ref _hotkeyStatus, value); }

    private void LoadHotkeys()
    {
        var rows = new (HotkeyAction Action, string Label)[]
        {
            (HotkeyAction.OpenClose, "Open / close ZLimiter"),
            (HotkeyAction.ShowHideTray, "Show / hide tray window"),
            (HotkeyAction.ToggleAllLimits, "Enable / disable all limits"),
            (HotkeyAction.ToggleSelectedRule, "Toggle selected rule"),
            (HotkeyAction.BlockSelectedApp, "Block selected app"),
            (HotkeyAction.AllowSelectedApp, "Allow selected app"),
            (HotkeyAction.PauseResumeMonitoring, "Pause / resume monitoring"),
            (HotkeyAction.QuickRulePopup, "Open quick rule popup")
        };
        Hotkeys.Clear();
        foreach (var r in rows)
        {
            Settings.Hotkeys.TryGetValue(r.Action.ToString(), out var g);
            Hotkeys.Add(new HotkeyRow(r.Action, r.Label, g ?? string.Empty));
        }
    }

    private void SaveHotkeys()
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Hotkeys)
        {
            if (string.IsNullOrWhiteSpace(row.Gesture)) continue;
            if (seen.TryGetValue(row.Gesture, out var other))
            {
                HotkeyStatus = $"Conflict: '{row.Gesture}' is assigned to both \"{other}\" and \"{row.Label}\". Clear one first.";
                return;
            }
            seen[row.Gesture] = row.Label;
        }

        var map = new Dictionary<string, string>();
        foreach (var row in Hotkeys)
            if (!string.IsNullOrWhiteSpace(row.Gesture)) map[row.Action.ToString()] = row.Gesture.Trim();

        Settings.Hotkeys = map;
        _store.SaveSettings(Settings);
        _reloadHotkeys?.Invoke();
        HotkeyStatus = "Hotkeys saved.";
    }

    /// <summary>Display options for the speed-unit ComboBox (index 0 = bytes, 1 = bits).</summary>
    public string[] SpeedModes { get; } =
    {
        "Bytes per second  (B/s, KB/s, MB/s, GB/s)",
        "Bits per second  (bps, Kbps, Mbps, Gbps)"
    };

    private int _selectedSpeedModeIndex;
    public int SelectedSpeedModeIndex
    {
        get => _selectedSpeedModeIndex;
        set
        {
            if (!SetProperty(ref _selectedSpeedModeIndex, value) || _loading) return;
            var system = value == 1 ? SpeedUnitSystem.Bits : SpeedUnitSystem.Bytes;
            Settings.SpeedUnitSystem = system;
            _store.SaveSettings(Settings);
            UnitPreferences.SetSystem(system);   // re-renders the whole UI
        }
    }

    private bool _startWithWindows;
    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (!SetProperty(ref _startWithWindows, value) || _loading) return;
            StartupManager.SetEnabled(value);
        }
    }

    private bool _minimizeToTray;
    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set
        {
            if (!SetProperty(ref _minimizeToTray, value) || _loading) return;
            Settings.MinimizeToTray = value;
            _store.SaveSettings(Settings);
        }
    }

    private bool _startMinimized;
    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (!SetProperty(ref _startMinimized, value) || _loading) return;
            Settings.StartMinimized = value;
            _store.SaveSettings(Settings);
        }
    }

    private bool _isDarkTheme;
    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (!SetProperty(ref _isDarkTheme, value) || _loading) return;
            Settings.Theme = value ? AppTheme.Dark : AppTheme.Light;
            _store.SaveSettings(Settings);
            ThemeManager.Apply(Settings.Theme);
        }
    }

    private int _retentionDays = 30;
    /// <summary>How many days of connection history/log to keep before cleanup (1-365).</summary>
    public int HistoryRetentionDays
    {
        get => _retentionDays;
        set
        {
            int clamped = Math.Clamp(value, 1, 365);
            if (!SetProperty(ref _retentionDays, clamped) || _loading) return;
            Settings.HistoryRetentionDays = clamped;
            _store.SaveSettings(Settings);
        }
    }

    public AsyncRelayCommand ResetRulesCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }

    private string _resetStatus = string.Empty;
    public string ResetStatus { get => _resetStatus; set => SetProperty(ref _resetStatus, value); }

    private string _historyStatus = string.Empty;
    public string HistoryStatus { get => _historyStatus; set => SetProperty(ref _historyStatus, value); }

    private void ClearHistory()
    {
        var confirm = MessageBox.Show(
            "Clear all connection history and log entries? This cannot be undone.",
            "Clear connection history", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            using var conn = new ConnStore();
            conn.ClearAll();
            HistoryStatus = "Connection history cleared.";
        }
        catch (Exception ex)
        {
            HistoryStatus = "Failed: " + ex.Message;
        }
    }

    private async Task ResetRulesAsync()
    {
        var confirm = MessageBox.Show(
            "Remove every saved limit rule? This cannot be undone.",
            "Reset all rules", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var result = await _ipc.ResetRulesAsync();
        ResetStatus = result.Success ? "All rules cleared." : "Failed: " + result.Error;
    }
}

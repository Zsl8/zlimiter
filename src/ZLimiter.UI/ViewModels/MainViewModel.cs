using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

public enum NavPage { Dashboard, Rules, Statistics, Connections, Filters, Security, Settings, About }

/// <summary>
/// Root view model. Owns the IPC client, drives the 1 Hz refresh, exposes the four
/// pages, hosts the in-app edit overlay, and surfaces engine connection/health.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly IpcClient _ipc = new();
    private readonly RuleStore _store = new();
    private readonly DispatcherTimer _timer;
    private bool _refreshing;
    private int _statusPollCounter;
    private HotkeyManager? _hotkeys;
    private bool _limitsPaused;
    private bool _monitoringPaused;

    /// <summary>Raised by the Open/Close and Show/Hide-tray hotkeys; the window toggles visibility.</summary>
    public event Action? WindowToggleRequested;

    public DashboardViewModel Dashboard { get; }
    public RulesViewModel Rules { get; }
    public StatisticsViewModel Statistics { get; }
    public ConnectionsViewModel Connections { get; }
    public FiltersViewModel Filters { get; }
    public SecurityViewModel Security { get; }
    public SettingsViewModel Settings { get; }

    /// <summary>Pure-UI transient notifications (top-right). Never touches the engine.</summary>
    public ToastService Toasts { get; } = new();

    public MainViewModel()
    {
        Dashboard = new DashboardViewModel(ApplyRuleAsync, ClearRuleAsync);
        Rules = new RulesViewModel(_ipc, OpenEditFromRule);
        Statistics = new StatisticsViewModel();
        Connections = new ConnectionsViewModel(_ipc, OpenEditForApp, CreateFilterFromConnection);
        Filters = new FiltersViewModel(_ipc);
        Security = new SecurityViewModel(_ipc);
        Settings = new SettingsViewModel(_store, _ipc, ReloadHotkeys);

        // Both the dashboard and the rules page open the SAME in-app overlay.
        Dashboard.EditRequested += OpenEditFromRow;

        StartEngineCommand = new AsyncRelayCommand(StartEngineAsync);

        // Apply saved display preferences before anything renders.
        ThemeManager.Apply(Settings.Settings.Theme);
        UnitPreferences.Initialize(Settings.Settings.SpeedUnitSystem);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public void Start()
    {
        _timer.Start();
        _ = RefreshAsync();
    }

    private NavPage _selectedPage = NavPage.Dashboard;
    public NavPage SelectedPage
    {
        get => _selectedPage;
        set
        {
            var previous = _selectedPage;
            if (!SetProperty(ref _selectedPage, value)) return;
            if (previous == NavPage.Statistics) Statistics.Deactivate();
            if (previous == NavPage.Connections) Connections.Deactivate();
            if (value == NavPage.Rules) _ = Rules.RefreshAsync();
            else if (value == NavPage.Statistics) Statistics.Activate();
            else if (value == NavPage.Connections) Connections.Activate();
            else if (value == NavPage.Filters) Filters.Load();
            else if (value == NavPage.Security) Security.Activate();
        }
    }

    private bool _engineConnected;
    public bool EngineConnected { get => _engineConnected; set => SetProperty(ref _engineConnected, value); }

    private string _engineMessage = "Connecting to engine...";
    public string EngineMessage { get => _engineMessage; set => SetProperty(ref _engineMessage, value); }

    private bool _showEngineWarning;
    public bool ShowEngineWarning { get => _showEngineWarning; set => SetProperty(ref _showEngineWarning, value); }

    public AsyncRelayCommand StartEngineCommand { get; }

    // --- In-app edit overlay -------------------------------------------------
    private RuleEditViewModel? _editTarget;
    public RuleEditViewModel? EditTarget { get => _editTarget; private set => SetProperty(ref _editTarget, value); }

    private bool _isEditOpen;
    public bool IsEditOpen { get => _isEditOpen; private set => SetProperty(ref _isEditOpen, value); }

    // --- Ask-mode prompt overlay --------------------------------------------
    private AskPromptViewModel? _askTarget;
    public AskPromptViewModel? AskTarget { get => _askTarget; private set => SetProperty(ref _askTarget, value); }

    private bool _isAskOpen;
    public bool IsAskOpen { get => _isAskOpen; private set => SetProperty(ref _isAskOpen, value); }

    private async Task ResolveAskAsync(string id, AskDecision decision)
    {
        AskTarget = null;
        IsAskOpen = false;
        await _ipc.ResolveAskAsync(id, decision);
    }

    private void OpenEditFromRow(ProcessRowViewModel row, RuleType? initialType)
    {
        EditTarget = new RuleEditViewModel(row, SaveEditAsync, CancelEdit, initialType);
        IsEditOpen = true;
    }

    /// <summary>Opens the shared overlay to set a rule for an arbitrary app path (quick actions).</summary>
    private void OpenEditForApp(string path, string name, RuleType? initialType)
    {
        EditTarget = new RuleEditViewModel(name, path, ProcessIconExtractor.GetIcon(path), null, SaveEditAsync, CancelEdit, initialType);
        IsEditOpen = true;
    }

    /// <summary>Switches to the Filters page and pre-creates a filter from a connection.</summary>
    private void CreateFilterFromConnection(string addr, string host, int port, bool isTcp)
    {
        SelectedPage = NavPage.Filters;
        Filters.CreateFromConnection(addr, host, port, isTcp);
    }

    private void OpenEditFromRule(LimitRule rule, ImageSource icon)
    {
        string name = string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ExecutablePath : rule.DisplayName;
        EditTarget = new RuleEditViewModel(name, rule.ExecutablePath, icon, rule, SaveEditAsync, CancelEdit);
        IsEditOpen = true;
    }

    /// <summary>
    /// Persists an edited/created rule. Returns null on success, or an error string the
    /// editor shows (staying open) on failure. The editor is only closed once the engine
    /// has accepted the rule, so a failed save is never silent.
    /// </summary>
    private async Task<string?> SaveEditAsync(LimitRule rule)
    {
        IpcResponse result;
        try
        {
            result = await _ipc.SetRuleAsync(rule);
        }
        catch (Exception ex)
        {
            UiLog.Error($"SetRule threw for '{rule.Name}' ({rule.ExecutablePath}): {ex}");
            return "Could not reach the engine: " + ex.Message;
        }

        if (!result.Success)
        {
            string detail = string.IsNullOrWhiteSpace(result.Error)
                ? "the engine is not running. Use the \"Start engine\" button, then try again."
                : result.Error!;
            UiLog.Warn($"SetRule rejected for '{rule.Name}' ({rule.ExecutablePath}): {detail}");
            return "The rule could not be saved: " + detail;
        }

        UiLog.Info($"Rule saved by engine: '{rule.Name}' ({rule.ExecutablePath}) " +
                   $"down={rule.DownloadLimitBytesPerSec} up={rule.UploadLimitBytesPerSec} enabled={rule.Enabled}");
        CloseEdit();
        Toasts.Success($"Rule “{rule.Name}” saved");
        await Rules.RefreshAsync();
        await RefreshAsync();
        return null;
    }

    private void CancelEdit() => CloseEdit();

    private void CloseEdit()
    {
        IsEditOpen = false;
        EditTarget = null;
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var snapshot = await _ipc.GetSnapshotAsync();
            EngineConnected = _ipc.IsConnected;

            if (EngineConnected)
            {
                Dashboard.Update(snapshot);
                Dashboard.IsConnected = true;
                LiveTrafficHistory.Record(snapshot);

                if (AskTarget is null)
                {
                    var pending = await _ipc.GetPendingAskAsync();
                    if (pending.Count > 0)
                    {
                        AskTarget = new AskPromptViewModel(pending[0], ResolveAskAsync, OpenEditForApp);
                        IsAskOpen = true;
                    }
                }

                if (_statusPollCounter++ % 5 == 0)
                    await UpdateEngineStatusAsync();
            }
            else
            {
                Dashboard.IsConnected = false;
                EngineMessage = "Engine not running. Click Start engine to enable monitoring and limits.";
                ShowEngineWarning = true;
            }
        }
        catch
        {
            EngineConnected = false;
            ShowEngineWarning = true;
            EngineMessage = "Engine not reachable.";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task UpdateEngineStatusAsync()
    {
        EngineStatus? status = await _ipc.GetEngineStatusAsync();
        if (status is null) return;

        if (!status.MonitoringAvailable || !status.ShapingAvailable)
        {
            ShowEngineWarning = true;
            EngineMessage = status.ShapingAvailable
                ? "Monitoring only - limiting is offline. " + status.Detail
                : "Limiting unavailable. " + status.Detail;
        }
        else
        {
            ShowEngineWarning = false;
            EngineMessage = "Engine online - monitoring and limiting active.";
        }
    }

    private async Task StartEngineAsync()
    {
        var (ok, message) = ServiceLauncher.StartElevated();
        EngineMessage = message;
        if (!ok) return;

        await Task.Delay(1500);
        await RefreshAsync();
    }

    private async Task ApplyRuleAsync(LimitRule rule)
    {
        IpcResponse result;
        try
        {
            result = await _ipc.SetRuleAsync(rule);
        }
        catch (Exception ex)
        {
            UiLog.Error($"ApplyRule threw for '{rule.Name}' ({rule.ExecutablePath}): {ex}");
            EngineMessage = "Could not apply rule: " + ex.Message;
            ShowEngineWarning = true;
            return;
        }

        if (!result.Success)
        {
            // Surface the failure persistently (banner) instead of letting the next
            // refresh silently overwrite the message.
            UiLog.Warn($"ApplyRule rejected for '{rule.Name}' ({rule.ExecutablePath}): {result.Error}");
            EngineMessage = "Could not apply rule: " +
                (string.IsNullOrWhiteSpace(result.Error) ? "the engine is not running." : result.Error);
            ShowEngineWarning = true;
            return;
        }

        UiLog.Info($"Rule applied: '{rule.Name}' ({rule.ExecutablePath})");
        Toasts.Success(RuleToastText(rule));
        await RefreshAsync();
    }

    /// <summary>Friendly toast text for a freshly applied quick-action rule.</summary>
    private static string RuleToastText(LimitRule rule)
    {
        string who = string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.Name : rule.DisplayName;
        if (string.IsNullOrWhiteSpace(who)) who = "App";
        return rule.Type switch
        {
            RuleType.Block when rule.BlockMode == BlockMode.Deny => $"{who} blocked",
            RuleType.Block when rule.BlockMode == BlockMode.Allow => $"{who} allowed",
            RuleType.Block => $"{who} updated",
            RuleType.Limit => $"Limit applied to {who}",
            RuleType.Quota => $"Quota set for {who}",
            _ => $"Rule applied to {who}",
        };
    }

    private async Task ClearRuleAsync(string path)
    {
        await _ipc.RemoveRuleAsync(path);
        Toasts.Success("Rule removed");
        await RefreshAsync();
    }

    /// <summary>Called by the window once its handle exists, to register global hotkeys.</summary>
    public void AttachHotkeys(HotkeyManager manager)
    {
        _hotkeys = manager;
        ReloadHotkeys();
    }

    /// <summary>Re-registers hotkeys from the saved settings (called after edits in Settings).</summary>
    public void ReloadHotkeys() => _hotkeys?.Reload(Settings.Settings.Hotkeys);

    /// <summary>Dispatches a global hotkey to its action. Runs on the UI thread (WM_HOTKEY).</summary>
    public void ExecuteHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.OpenClose:
            case HotkeyAction.ShowHideTray:
                WindowToggleRequested?.Invoke();
                break;
            case HotkeyAction.ToggleAllLimits:
                _ = ToggleAllLimitsAsync();
                break;
            case HotkeyAction.ToggleSelectedRule:
                _ = ToggleSelectedRuleAsync();
                break;
            case HotkeyAction.BlockSelectedApp:
                _ = QuickSelectedAsync(BlockMode.Deny);
                break;
            case HotkeyAction.AllowSelectedApp:
                _ = QuickSelectedAsync(BlockMode.Allow);
                break;
            case HotkeyAction.PauseResumeMonitoring:
                ToggleMonitoring();
                break;
            case HotkeyAction.QuickRulePopup:
                if (Dashboard.SelectedProcess is { } row) OpenEditFromRow(row, null);
                break;
        }
    }

    private async Task ToggleAllLimitsAsync()
    {
        _limitsPaused = !_limitsPaused;
        if (_limitsPaused)
        {
            var rule = new LimitRule
            {
                ExecutablePath = "global:hotkey-pauseall",
                Name = "All limits paused (hotkey)",
                DisplayName = "All limits paused",
                Type = RuleType.Ignore,
                IgnoreScope = IgnoreScope.Enforcement,
                Enabled = true
            };
            await ApplyRuleAsync(rule);
            EngineMessage = "All limits paused (hotkey). Press the hotkey again to resume.";
            ShowEngineWarning = true;
        }
        else
        {
            await ClearRuleAsync("global:hotkey-pauseall");
            ShowEngineWarning = false;
        }
    }

    private async Task ToggleSelectedRuleAsync()
    {
        if (Dashboard.SelectedProcess?.CurrentRule is not { } rule) return;
        var clone = rule.Clone();
        clone.Enabled = !clone.Enabled;
        await ApplyRuleAsync(clone);
    }

    private async Task QuickSelectedAsync(BlockMode mode)
    {
        if (Dashboard.SelectedProcess is not { } sel) return;
        var rule = sel.CurrentRule?.Clone() ?? new LimitRule();
        rule.ExecutablePath = sel.ExecutablePath;
        if (string.IsNullOrWhiteSpace(rule.DisplayName)) rule.DisplayName = sel.ProcessName;
        if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = sel.ProcessName;
        rule.Type = RuleType.Block;
        rule.UseTrafficShaping = false;
        rule.BlockMode = mode;
        rule.Enabled = true;
        rule.Unlimited = false;
        await ApplyRuleAsync(rule);
    }

    private void ToggleMonitoring()
    {
        _monitoringPaused = !_monitoringPaused;
        if (_monitoringPaused)
        {
            _timer.Stop();
            EngineMessage = "Live monitoring paused (hotkey). Press again to resume.";
            ShowEngineWarning = true;
        }
        else
        {
            _timer.Start();
            ShowEngineWarning = false;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _hotkeys?.Dispose();
        _ipc.Dispose();
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>One remote rule shown in the connect-to-remote console.</summary>
public sealed class RemoteRuleRow : ObservableObject
{
    private readonly Func<RemoteRuleRow, bool, Task> _toggle;
    public LimitRule Rule { get; }

    public RemoteRuleRow(LimitRule rule, Func<RemoteRuleRow, bool, Task> toggle, AsyncRelayCommand removeCommand)
    {
        Rule = rule;
        _toggle = toggle;
        RemoveCommand = removeCommand;
    }

    public string Name => string.IsNullOrWhiteSpace(Rule.Name) ? Rule.ExecutablePath : Rule.Name;
    public string Summary
    {
        get
        {
            if (Rule.IsBlockRule) return Rule.BlockMode == BlockMode.Deny ? "Blocked" : "Allowed";
            if (Rule.DownloadLimitBytesPerSec == 0 && Rule.UploadLimitBytesPerSec == 0) return "No cap";
            return "Limited";
        }
    }

    public bool Enabled
    {
        get => Rule.Enabled;
        set { if (value != Rule.Enabled) { Rule.Enabled = value; OnPropertyChanged(); _ = _toggle(this, value); } }
    }

    public AsyncRelayCommand RemoveCommand { get; }
}

/// <summary>
/// Security page: remote administration and the local developer API (both off by default,
/// both token-authenticated). ZLimiter no longer restricts local Windows users - any local
/// user can open and change everything here; the remote-admin and API tokens still protect
/// access from outside the machine.
/// </summary>
public sealed class SecurityViewModel : ObservableObject
{
    private readonly IpcClient _ipc;
    private readonly RemoteClient _remote = new();

    public SecurityViewModel(IpcClient ipc)
    {
        _ipc = ipc;
        SaveRemoteCommand = new AsyncRelayCommand(SaveRemoteAsync);
        GenerateTokenCommand = new AsyncRelayCommand(GenerateTokenAsync);
        ConnectCommand = new AsyncRelayCommand(ConnectAsync);
        AddRemoteBlockCommand = new AsyncRelayCommand(AddRemoteBlockAsync);
        SaveApiCommand = new AsyncRelayCommand(SaveApiAsync);
        GenerateApiTokenCommand = new AsyncRelayCommand(GenerateApiTokenAsync);
    }

    public AsyncRelayCommand SaveRemoteCommand { get; }
    public AsyncRelayCommand GenerateTokenCommand { get; }
    public AsyncRelayCommand ConnectCommand { get; }
    public AsyncRelayCommand AddRemoteBlockCommand { get; }
    public AsyncRelayCommand SaveApiCommand { get; }
    public AsyncRelayCommand GenerateApiTokenCommand { get; }

    // ---- account / page status ---------------------------------------------
    private string _accountText = "Checking account...";
    public string AccountText { get => _accountText; private set => SetProperty(ref _accountText, value); }

    /// <summary>True once the page has successfully talked to the engine at least once.</summary>
    private bool _isServiceOnline;
    public bool IsServiceOnline { get => _isServiceOnline; private set => SetProperty(ref _isServiceOnline, value); }

    /// <summary>A page-level notice (engine offline / load error). Empty = hidden.</summary>
    private string _statusBanner = string.Empty;
    public string StatusBanner { get => _statusBanner; private set { if (SetProperty(ref _statusBanner, value)) OnPropertyChanged(nameof(HasStatusBanner)); } }
    public bool HasStatusBanner => !string.IsNullOrEmpty(_statusBanner);

    // ---- this PC remote admin ----------------------------------------------
    private bool _remoteEnabled;
    public bool RemoteEnabled { get => _remoteEnabled; set => SetProperty(ref _remoteEnabled, value); }

    private string _bindAddress = "127.0.0.1";
    public string BindAddress { get => _bindAddress; set => SetProperty(ref _bindAddress, value); }

    private string _portText = "48700";
    public string PortText { get => _portText; set => SetProperty(ref _portText, value); }

    private bool _hasToken;
    public bool HasToken { get => _hasToken; private set => SetProperty(ref _hasToken, value); }

    private string _generatedToken = string.Empty;
    public string GeneratedToken { get => _generatedToken; private set { if (SetProperty(ref _generatedToken, value)) OnPropertyChanged(nameof(HasGeneratedToken)); } }
    public bool HasGeneratedToken => !string.IsNullOrEmpty(_generatedToken);

    private bool _rViewTraffic = true, _rViewStats = true, _rEditRules = true, _rToggleLimits = true;
    public bool RViewTraffic { get => _rViewTraffic; set => SetProperty(ref _rViewTraffic, value); }
    public bool RViewStats { get => _rViewStats; set => SetProperty(ref _rViewStats, value); }
    public bool REditRules { get => _rEditRules; set => SetProperty(ref _rEditRules, value); }
    public bool RToggleLimits { get => _rToggleLimits; set => SetProperty(ref _rToggleLimits, value); }

    private string _remoteStatus = string.Empty;
    public string RemoteStatus { get => _remoteStatus; private set => SetProperty(ref _remoteStatus, value); }

    // ---- connect to remote --------------------------------------------------
    private string _connAddress = string.Empty;
    public string ConnAddress { get => _connAddress; set => SetProperty(ref _connAddress, value); }
    private string _connPortText = "48700";
    public string ConnPortText { get => _connPortText; set => SetProperty(ref _connPortText, value); }
    private string _connToken = string.Empty;
    public string ConnToken { get => _connToken; set => SetProperty(ref _connToken, value); }
    private string _newBlockPath = string.Empty;
    public string NewBlockPath { get => _newBlockPath; set => SetProperty(ref _newBlockPath, value); }

    private string _connStatus = string.Empty;
    public string ConnStatus { get => _connStatus; private set => SetProperty(ref _connStatus, value); }

    public ObservableCollection<RemoteRuleRow> RemoteRules { get; } = new();

    // ---- local developer API ------------------------------------------------
    private bool _apiEnabled;
    public bool ApiEnabled { get => _apiEnabled; set => SetProperty(ref _apiEnabled, value); }

    private string _apiPortText = "48780";
    public string ApiPortText { get => _apiPortText; set => SetProperty(ref _apiPortText, value); }

    private bool _apiHasToken;
    public bool ApiHasToken { get => _apiHasToken; private set => SetProperty(ref _apiHasToken, value); }

    private string _apiGeneratedToken = string.Empty;
    public string ApiGeneratedToken { get => _apiGeneratedToken; private set { if (SetProperty(ref _apiGeneratedToken, value)) OnPropertyChanged(nameof(HasApiGeneratedToken)); } }
    public bool HasApiGeneratedToken => !string.IsNullOrEmpty(_apiGeneratedToken);

    private string _apiStatus = string.Empty;
    public string ApiStatus { get => _apiStatus; private set => SetProperty(ref _apiStatus, value); }

    private async Task SaveApiAsync()
    {
        if (ApiEnabled && !ApiHasToken && !HasApiGeneratedToken)
        {
            ApiStatus = "Generate an API token before enabling the API.";
            return;
        }
        if (!int.TryParse(ApiPortText.Trim(), out int port) || port < 1 || port > 65535)
        {
            ApiStatus = "Enter a valid port (1-65535).";
            return;
        }
        var settings = new LocalApiSettings { Enabled = ApiEnabled, Port = port, TokenHash = "set" };
        var r = await _ipc.SetLocalApiSettingsAsync(settings);
        ApiStatus = r.Success ? "API settings saved." : "Failed: " + r.Error;
        if (r.Success) ApiHasToken = ApiHasToken || HasApiGeneratedToken;
    }

    private async Task GenerateApiTokenAsync()
    {
        var r = await _ipc.GenerateLocalApiTokenAsync();
        if (r.Success && !string.IsNullOrEmpty(r.Token))
        {
            ApiGeneratedToken = r.Token;
            ApiHasToken = true;
            ApiStatus = "New API token generated. Copy it now - it is shown only once.";
        }
        else
        {
            ApiStatus = "Failed: " + r.Error;
        }
    }

    public async void Activate() => await LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            var who = await _ipc.WhoAmIAsync();

            // If the engine is not running the call fails closed. Don't silently leave the
            // whole page blank - tell the user exactly why and how to fix it. (The buttons
            // stay clickable; they will report the same offline state if used.)
            if (!who.Success)
            {
                IsServiceOnline = false;
                AccountText = "Engine offline";
                StatusBanner = "The ZLimiter engine is not running, so these settings can't be loaded or changed yet. " +
                               "Start the engine from the Dashboard banner, then reopen this page.";
                UiLog.Warn("Security page load skipped: engine offline (" + (who.Error ?? "no response") + ").");
                return;
            }

            IsServiceOnline = true;
            StatusBanner = string.Empty;
            AccountText = string.IsNullOrWhiteSpace(who.CurrentUser) ? "This PC" : who.CurrentUser;

            var rs = (await _ipc.GetRemoteSettingsAsync()).RemoteSettings ?? new RemoteAdminSettings();
            RemoteEnabled = rs.Enabled;
            BindAddress = rs.BindAddress;
            PortText = rs.Port.ToString();
            HasToken = rs.HasToken;
            RViewTraffic = rs.RemotePermissions.Contains(PermissionKind.ViewTraffic);
            RViewStats = rs.RemotePermissions.Contains(PermissionKind.ViewStats);
            REditRules = rs.RemotePermissions.Contains(PermissionKind.EditRules);
            RToggleLimits = rs.RemotePermissions.Contains(PermissionKind.ToggleLimits);

            var api = (await _ipc.GetLocalApiSettingsAsync()).LocalApiSettings ?? new LocalApiSettings();
            ApiEnabled = api.Enabled;
            ApiPortText = api.Port.ToString();
            ApiHasToken = api.HasToken;
        }
        catch (Exception ex)
        {
            IsServiceOnline = false;
            StatusBanner = "Could not load security settings: " + ex.Message;
            UiLog.Error("Security page load failed: " + ex);
        }
    }

    private List<PermissionKind> BuildRemotePerms()
    {
        var l = new List<PermissionKind>();
        if (RViewTraffic) l.Add(PermissionKind.ViewTraffic);
        if (RViewStats) l.Add(PermissionKind.ViewStats);
        if (REditRules) l.Add(PermissionKind.EditRules);
        if (RToggleLimits) l.Add(PermissionKind.ToggleLimits);
        return l;
    }

    private async Task SaveRemoteAsync()
    {
        if (RemoteEnabled && !HasToken && !HasGeneratedToken)
        {
            RemoteStatus = "Generate an access token before enabling remote administration.";
            return;
        }
        if (RemoteEnabled)
        {
            string msg = string.Equals(BindAddress.Trim(), "127.0.0.1") || string.Equals(BindAddress.Trim(), "localhost")
                ? "Enable remote administration on loopback (this PC only)?"
                : $"Enable remote administration bound to {BindAddress}? This exposes a control endpoint on your network. Use only on a trusted network or over a VPN/SSH tunnel - the token authenticates but traffic is not encrypted in this build.";
            if (MessageBox.Show(msg, "Enable remote administration", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        if (!int.TryParse(PortText.Trim(), out int port) || port < 1 || port > 65535)
        {
            RemoteStatus = "Enter a valid port (1-65535).";
            return;
        }

        var settings = new RemoteAdminSettings
        {
            Enabled = RemoteEnabled,
            BindAddress = string.IsNullOrWhiteSpace(BindAddress) ? "127.0.0.1" : BindAddress.Trim(),
            Port = port,
            TokenHash = "set", // sentinel: preserve the existing hash on the service
            RemotePermissions = BuildRemotePerms()
        };
        var r = await _ipc.SetRemoteSettingsAsync(settings);
        RemoteStatus = r.Success ? "Remote settings saved." : "Failed: " + r.Error;
        if (r.Success) HasToken = HasToken || HasGeneratedToken;
    }

    private async Task GenerateTokenAsync()
    {
        var r = await _ipc.GenerateRemoteTokenAsync();
        if (r.Success && !string.IsNullOrEmpty(r.Token))
        {
            GeneratedToken = r.Token;
            HasToken = true;
            RemoteStatus = "New token generated. Copy it now - it is shown only once.";
        }
        else
        {
            RemoteStatus = "Failed: " + r.Error;
        }
    }

    // ---- connect-to-remote console -----------------------------------------
    private string Url => RemoteClient.BaseUrl(ConnAddress.Trim(), int.TryParse(ConnPortText.Trim(), out int p) ? p : 48700);

    private async Task ConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(ConnAddress) || string.IsNullOrWhiteSpace(ConnToken))
        {
            ConnStatus = "Enter the remote address and token.";
            return;
        }

        var status = await _remote.GetStatus(Url, ConnToken.Trim());
        if (!status.Success)
        {
            ConnStatus = "Connect failed: " + status.Error;
            RemoteRules.Clear();
            return;
        }

        var snap = await _remote.GetSnapshot(Url, ConnToken.Trim());
        int active = snap.Snapshot?.Count(s => s.IsActive) ?? 0;
        long down = snap.Snapshot?.Sum(s => s.DownloadBytesPerSec) ?? 0;
        long up = snap.Snapshot?.Sum(s => s.UploadBytesPerSec) ?? 0;

        var rules = await _remote.GetRules(Url, ConnToken.Trim());
        RemoteRules.Clear();
        foreach (var rule in (rules.Rules ?? new List<LimitRule>()).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            RemoteRules.Add(new RemoteRuleRow(rule, ToggleRemoteAsync, new AsyncRelayCommand(() => RemoveRemoteAsync(rule))));

        ConnStatus = $"Connected. {active} active apps, down {SpeedFormatter.Rate(down)}, up {SpeedFormatter.Rate(up)} - {RemoteRules.Count} rules.";
    }

    private async Task ToggleRemoteAsync(RemoteRuleRow row, bool enabled)
    {
        var r = await _remote.SetRule(Url, ConnToken.Trim(), row.Rule);
        ConnStatus = r.Success ? $"Updated {row.Name}." : "Failed: " + r.Error;
    }

    private async Task RemoveRemoteAsync(LimitRule rule)
    {
        var r = await _remote.RemoveRule(Url, ConnToken.Trim(), rule.ExecutablePath);
        ConnStatus = r.Success ? "Rule removed." : "Failed: " + r.Error;
        if (r.Success) await ConnectAsync();
    }

    private async Task AddRemoteBlockAsync()
    {
        if (string.IsNullOrWhiteSpace(NewBlockPath))
        {
            ConnStatus = "Enter an executable path to block.";
            return;
        }
        var rule = new LimitRule
        {
            ExecutablePath = NewBlockPath.Trim(),
            Name = System.IO.Path.GetFileName(NewBlockPath.Trim()),
            Type = RuleType.Block,
            UseTrafficShaping = false,
            BlockMode = BlockMode.Deny,
            Enabled = true
        };
        var r = await _remote.SetRule(Url, ConnToken.Trim(), rule);
        ConnStatus = r.Success ? "Remote block rule created." : "Failed: " + r.Error;
        if (r.Success) { NewBlockPath = string.Empty; await ConnectAsync(); }
    }
}

using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZLimiter.Core.Models;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>
/// In-app Ask-mode prompt: an app is trying to connect and has no clear rule. The user
/// chooses to allow/block once, always allow/block (saved as a rule), or open the editor.
/// </summary>
public sealed class AskPromptViewModel : ObservableObject
{
    private readonly AskRequest _req;

    public AskPromptViewModel(AskRequest req, Func<string, AskDecision, Task> resolve,
        Action<string, string, RuleType?> openEditor)
    {
        _req = req;
        Icon = ProcessIconExtractor.GetIcon(req.ExecutablePath);

        AllowOnceCommand = new AsyncRelayCommand(() => resolve(req.Id, AskDecision.AllowOnce));
        BlockOnceCommand = new AsyncRelayCommand(() => resolve(req.Id, AskDecision.BlockOnce));
        AlwaysAllowCommand = new AsyncRelayCommand(() => resolve(req.Id, AskDecision.AlwaysAllow));
        AlwaysBlockCommand = new AsyncRelayCommand(() => resolve(req.Id, AskDecision.AlwaysBlock));
        CreateRuleCommand = new AsyncRelayCommand(async () =>
        {
            await resolve(req.Id, AskDecision.AllowOnce);
            openEditor(req.ExecutablePath, DisplayName, null);
        });
    }

    public ImageSource Icon { get; }
    public string DisplayName => string.IsNullOrWhiteSpace(_req.DisplayName) ? _req.ProcessName : _req.DisplayName;
    public string ProcessName => _req.ProcessName;
    public string Path => _req.ExecutablePath;

    public string Remote => string.IsNullOrWhiteSpace(_req.RemoteHost)
        ? (string.IsNullOrWhiteSpace(_req.RemoteAddress) ? "unknown" : _req.RemoteAddress)
        : $"{_req.RemoteHost}  ({_req.RemoteAddress})";

    public string Endpoint => $"port {_req.RemotePort} / {(_req.IsTcp ? "TCP" : "UDP")}";

    public AsyncRelayCommand AllowOnceCommand { get; }
    public AsyncRelayCommand BlockOnceCommand { get; }
    public AsyncRelayCommand AlwaysAllowCommand { get; }
    public AsyncRelayCommand AlwaysBlockCommand { get; }
    public AsyncRelayCommand CreateRuleCommand { get; }
}

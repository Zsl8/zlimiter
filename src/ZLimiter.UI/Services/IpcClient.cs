using System.IO;
using System.IO.Pipes;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;

namespace ZLimiter.UI.Services;

/// <summary>
/// Talks to the ZLimiter service over the local named pipe. Maintains one connection,
/// reconnecting transparently if the service restarts. A semaphore serializes requests
/// so the single pipe is never interleaved.
/// </summary>
public sealed class IpcClient : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;

    public bool IsConnected => _pipe is { IsConnected: true };

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_pipe is { IsConnected: true }) return;

        _pipe?.Dispose();
        _pipe = new NamedPipeClientStream(".", IpcConstants.PipeName,
            PipeDirection.InOut, PipeOptions.Asynchronous);

        // Short timeout so the UI can quickly fall back to "service not running".
        await _pipe.ConnectAsync(1500, ct).ConfigureAwait(false);
    }

    private async Task<IpcResponse> SendAsync(IpcRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
            await IpcCodec.WriteMessageAsync(_pipe!, request, ct).ConfigureAwait(false);
            var response = await IpcCodec.ReadMessageAsync<IpcResponse>(_pipe!, ct).ConfigureAwait(false);
            return response ?? IpcResponse.Fail("No response from service.");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException
                                      or EndOfStreamException or ObjectDisposedException)
        {
            _pipe?.Dispose();
            _pipe = null;
            return IpcResponse.Fail(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
        => (await SendAsync(new IpcRequest { Type = IpcRequestType.Ping }, ct)).Success;

    public async Task<List<ProcessNetInfo>> GetSnapshotAsync(CancellationToken ct = default)
        => (await SendAsync(new IpcRequest { Type = IpcRequestType.GetSnapshot }, ct)).Snapshot ?? new();

    public async Task<List<LimitRule>> GetRulesAsync(CancellationToken ct = default)
        => (await SendAsync(new IpcRequest { Type = IpcRequestType.GetRules }, ct)).Rules ?? new();

    public async Task<IpcResponse> SetRuleAsync(LimitRule rule, CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.SetRule, Rule = rule }, ct);

    public async Task<IpcResponse> RemoveRuleAsync(string executablePath, CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.RemoveRule, ExecutablePath = executablePath }, ct);

    public async Task<IpcResponse> ResetRulesAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.ResetRules }, ct);

    public async Task<EngineStatus?> GetEngineStatusAsync(CancellationToken ct = default)
        => (await SendAsync(new IpcRequest { Type = IpcRequestType.GetEngineStatus }, ct)).Status;

    public async Task<IpcResponse> WhoAmIAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.WhoAmI }, ct);

    public async Task<IpcResponse> GetRemoteSettingsAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.GetRemoteSettings }, ct);

    public async Task<IpcResponse> SetRemoteSettingsAsync(RemoteAdminSettings settings, CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.SetRemoteSettings, Remote = settings }, ct);

    public async Task<IpcResponse> GenerateRemoteTokenAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.GenerateRemoteToken }, ct);

    public async Task<IpcResponse> GetLocalApiSettingsAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.GetLocalApiSettings }, ct);

    public async Task<IpcResponse> SetLocalApiSettingsAsync(LocalApiSettings settings, CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.SetLocalApiSettings, LocalApi = settings }, ct);

    public async Task<IpcResponse> GenerateLocalApiTokenAsync(CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.GenerateLocalApiToken }, ct);

    public async Task<List<AskRequest>> GetPendingAskAsync(CancellationToken ct = default)
        => (await SendAsync(new IpcRequest { Type = IpcRequestType.GetPendingAsk }, ct)).PendingAsks ?? new();

    public async Task<IpcResponse> ResolveAskAsync(string askId, AskDecision decision, CancellationToken ct = default)
        => await SendAsync(new IpcRequest { Type = IpcRequestType.ResolveAsk, AskId = askId, AskDecision = decision }, ct);

    public void Dispose()
    {
        _pipe?.Dispose();
        _gate.Dispose();
    }
}

using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;
using ZLimiter.Core.Util;

namespace ZLimiter.Service;

/// <summary>
/// Optional remote-administration HTTP endpoint. It never listens unless remote admin is
/// explicitly enabled AND a token has been set, and it binds to loopback by default. Every
/// request must present a valid bearer token (verified against a stored hash in constant
/// time) and is then gated against the configured remote permissions before the shared
/// request handler runs. Requests are processed as a distinct "remote" caller.
/// </summary>
public sealed class RemoteAdminServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Func<IpcRequest, CallerContext, IpcResponse> _handler;
    private readonly ILoggerLike _log;
    private readonly object _gate = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile RemoteAdminSettings _settings = new();

    public RemoteAdminServer(Func<IpcRequest, CallerContext, IpcResponse> handler, ILoggerLike log)
    {
        _handler = handler;
        _log = log;
    }

    /// <summary>Starts or stops the listener to match the settings. Off unless enabled + token.</summary>
    public void ApplySettings(RemoteAdminSettings settings)
    {
        lock (_gate)
        {
            _settings = settings ?? new RemoteAdminSettings();
            Stop();
            if (_settings.ShouldListen) StartLocked();
        }
    }

    private void StartLocked()
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{_settings.BindAddress}:{_settings.Port}/");
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = AcceptLoop(listener, _cts.Token);
            _log.Info($"Remote administration listening on {_settings.BindAddress}:{_settings.Port}.");
        }
        catch (Exception ex)
        {
            _log.Warn("Remote administration failed to start: " + ex.Message);
            _listener = null;
        }
    }

    private void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        try { _listener?.Close(); } catch { /* ignore */ }
        _listener = null;
        _cts = null;
    }

    private async Task AcceptLoop(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            var settings = _settings;

            string auth = context.Request.Headers["Authorization"] ?? string.Empty;
            string token = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? auth.Substring(7).Trim() : string.Empty;
            if (!TokenAuth.Verify(token, settings.TokenHash))
            {
                await WriteJson(context, 401, IpcResponse.Fail("Unauthorized.")).ConfigureAwait(false);
                return;
            }

            string path = context.Request.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? string.Empty;
            string method = context.Request.HttpMethod.ToUpperInvariant();
            string body = await ReadBody(context).ConfigureAwait(false);

            var (request, perm) = Route(method, path, body);
            if (request is null)
            {
                await WriteJson(context, 404, IpcResponse.Fail("Unknown endpoint.")).ConfigureAwait(false);
                return;
            }
            if (perm is { } p && !settings.RemotePermissions.Contains(p))
            {
                await WriteJson(context, 403, IpcResponse.Fail($"Remote permission denied: {p}.")).ConfigureAwait(false);
                return;
            }

            var response = _handler(request, new CallerContext(false, "(remote)", true));
            await WriteJson(context, response.Success ? 200 : 400, response).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await WriteJson(context, 500, IpcResponse.Fail(ex.Message)).ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    private sealed class PathBody { public string? ExecutablePath { get; set; } }

    private static (IpcRequest? Request, PermissionKind? Perm) Route(string method, string path, string body) =>
        (method, path) switch
        {
            ("GET", "/api/v1/whoami") => (new IpcRequest { Type = IpcRequestType.WhoAmI }, (PermissionKind?)null),
            ("GET", "/api/v1/status") => (new IpcRequest { Type = IpcRequestType.GetEngineStatus }, PermissionKind.ViewTraffic),
            ("GET", "/api/v1/snapshot") => (new IpcRequest { Type = IpcRequestType.GetSnapshot }, PermissionKind.ViewTraffic),
            ("GET", "/api/v1/rules") => (new IpcRequest { Type = IpcRequestType.GetRules }, PermissionKind.ViewTraffic),
            ("POST", "/api/v1/rules") => (new IpcRequest { Type = IpcRequestType.SetRule, Rule = Deserialize<LimitRule>(body) }, PermissionKind.EditRules),
            ("POST", "/api/v1/rules/remove") => (new IpcRequest { Type = IpcRequestType.RemoveRule, ExecutablePath = Deserialize<PathBody>(body)?.ExecutablePath }, PermissionKind.EditRules),
            ("POST", "/api/v1/rules/reset") => (new IpcRequest { Type = IpcRequestType.ResetRules }, PermissionKind.EditRules),
            _ => (null, null)
        };

    private static T? Deserialize<T>(string body) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(body, JsonOpts); }
        catch { return null; }
    }

    private static async Task<string> ReadBody(HttpListenerContext context)
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static async Task WriteJson(HttpListenerContext context, int status, IpcResponse response)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, JsonOpts);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        context.Response.Close();
    }

    public void Dispose()
    {
        lock (_gate) Stop();
    }
}

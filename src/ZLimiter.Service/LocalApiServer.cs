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
/// Local developer API. Disabled by default; only listens on 127.0.0.1 (never the network)
/// and only when enabled with a token. Every request needs a valid bearer token (hashed,
/// constant-time verified). To reach the API remotely, use Remote Administration instead.
/// Requests run through the shared handler as a trusted local caller.
/// </summary>
public sealed class LocalApiServer : IDisposable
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
    private volatile LocalApiSettings _settings = new();

    public LocalApiServer(Func<IpcRequest, CallerContext, IpcResponse> handler, ILoggerLike log)
    {
        _handler = handler;
        _log = log;
    }

    public void ApplySettings(LocalApiSettings settings)
    {
        lock (_gate)
        {
            _settings = settings ?? new LocalApiSettings();
            Stop();
            if (_settings.ShouldListen) StartLocked();
        }
    }

    private void StartLocked()
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_settings.Port}/");  // loopback only, always
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = AcceptLoop(listener, _cts.Token);
            _log.Info($"Local API listening on 127.0.0.1:{_settings.Port}.");
        }
        catch (Exception ex)
        {
            _log.Warn("Local API failed to start: " + ex.Message);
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

            var request = Route(method, path, body);
            if (request is null)
            {
                await WriteJson(context, 404, IpcResponse.Fail("Unknown endpoint.")).ConfigureAwait(false);
                return;
            }

            var response = _handler(request, new CallerContext(false, "(localapi)", true));
            await WriteJson(context, response.Success ? 200 : 400, response).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await WriteJson(context, 500, IpcResponse.Fail(ex.Message)).ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    private sealed class PathBody { public string? ExecutablePath { get; set; } }

    private static IpcRequest? Route(string method, string path, string body) =>
        (method, path) switch
        {
            ("GET", "/api/v1/status") => new IpcRequest { Type = IpcRequestType.GetEngineStatus },
            ("GET", "/api/v1/traffic") => new IpcRequest { Type = IpcRequestType.GetSnapshot },
            ("GET", "/api/v1/apps") => new IpcRequest { Type = IpcRequestType.GetSnapshot },
            ("GET", "/api/v1/rules") => new IpcRequest { Type = IpcRequestType.GetRules },
            ("POST", "/api/v1/rules") => new IpcRequest { Type = IpcRequestType.SetRule, Rule = Deserialize<LimitRule>(body) },
            ("POST", "/api/v1/rules/remove") => new IpcRequest { Type = IpcRequestType.RemoveRule, ExecutablePath = Deserialize<PathBody>(body)?.ExecutablePath },
            ("POST", "/api/v1/rules/reset") => new IpcRequest { Type = IpcRequestType.ResetRules },
            ("GET", "/api/v1/stats") => new IpcRequest { Type = IpcRequestType.GetStatsSummary },
            ("GET", "/api/v1/connections") => new IpcRequest { Type = IpcRequestType.GetConnections },
            ("GET", "/api/v1/events") => new IpcRequest { Type = IpcRequestType.GetConnectionEvents },
            _ => null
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

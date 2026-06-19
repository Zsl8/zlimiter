using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZLimiter.Core.Ipc;
using ZLimiter.Core.Models;

namespace ZLimiter.UI.Services;

/// <summary>
/// Client for a remote ZLimiter's administration API. Every request carries the bearer
/// token; responses are the same <see cref="IpcResponse"/> shape the local service uses.
/// </summary>
public sealed class RemoteClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private async Task<IpcResponse> SendAsync(string baseUrl, string token, HttpMethod method, string pathSeg, object? body)
    {
        try
        {
            using var req = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + pathSeg);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
                req.Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");
            else if (method == HttpMethod.Post)
                req.Content = new StringContent("{}", Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return IpcResponse.Fail("Empty response (" + (int)resp.StatusCode + ").");
            return JsonSerializer.Deserialize<IpcResponse>(json, JsonOpts) ?? IpcResponse.Fail("Bad response.");
        }
        catch (Exception ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
    }

    public static string BaseUrl(string address, int port) => $"http://{address}:{port}";

    public Task<IpcResponse> GetStatus(string url, string token) => SendAsync(url, token, HttpMethod.Get, "/api/v1/status", null);
    public Task<IpcResponse> GetSnapshot(string url, string token) => SendAsync(url, token, HttpMethod.Get, "/api/v1/snapshot", null);
    public Task<IpcResponse> GetRules(string url, string token) => SendAsync(url, token, HttpMethod.Get, "/api/v1/rules", null);
    public Task<IpcResponse> SetRule(string url, string token, LimitRule rule) => SendAsync(url, token, HttpMethod.Post, "/api/v1/rules", rule);
    public Task<IpcResponse> RemoveRule(string url, string token, string path) => SendAsync(url, token, HttpMethod.Post, "/api/v1/rules/remove", new { executablePath = path });

    public void Dispose() => _http.Dispose();
}

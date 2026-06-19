using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ZLimiter.UI.Services;

/// <summary>Result of a VirusTotal hash lookup, shaped for display.</summary>
public sealed class VirusTotalResult
{
    public bool Ok { get; init; }
    public string Status { get; init; } = string.Empty;        // Clean / Suspicious / Malicious / Unknown / Error
    public string Ratio { get; init; } = string.Empty;          // e.g. "3 / 70"
    public string LastAnalysis { get; init; } = string.Empty;
    public string Link { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Optional VirusTotal lookups. Only ever performs a **hash lookup** (GET /files/{sha256}) -
/// it never uploads a file. Requires the user's own API key. Returns friendly messages for
/// the common failure cases (missing key, unknown hash, rate limit, network error).
/// </summary>
public sealed class VirusTotalClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string? ComputeSha256(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        }
        catch { return null; }
    }

    public async Task<VirusTotalResult> LookupHashAsync(string apiKey, string filePath)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new VirusTotalResult { Status = "Error", Message = "Enter your VirusTotal API key in Settings first." };
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new VirusTotalResult { Status = "Error", Message = "The executable could not be found to hash." };

        string? hash = ComputeSha256(filePath);
        if (hash is null)
            return new VirusTotalResult { Status = "Error", Message = "Could not read the file to compute its hash (it may be in use or protected)." };

        string link = "https://www.virustotal.com/gui/file/" + hash;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.virustotal.com/api/v3/files/" + hash);
            req.Headers.Add("x-apikey", apiKey);
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new VirusTotalResult { Ok = true, Status = "Unknown", Ratio = "-", Link = link,
                    Message = "VirusTotal has no record of this file's hash. No file was uploaded." };
            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                return new VirusTotalResult { Status = "Error", Message = "VirusTotal rejected the API key. Check it in Settings." };
            if ((int)resp.StatusCode == 429)
                return new VirusTotalResult { Status = "Error", Message = "VirusTotal rate limit reached. Wait a minute and try again (free keys allow ~4 lookups/min)." };
            if (!resp.IsSuccessStatusCode)
                return new VirusTotalResult { Status = "Error", Message = $"VirusTotal returned HTTP {(int)resp.StatusCode}." };

            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var attr = doc.RootElement.GetProperty("data").GetProperty("attributes");
            var stats = attr.GetProperty("last_analysis_stats");
            int mal = GetInt(stats, "malicious"), susp = GetInt(stats, "suspicious");
            int total = mal + susp + GetInt(stats, "harmless") + GetInt(stats, "undetected") + GetInt(stats, "timeout");
            string status = mal > 0 ? "Malicious" : susp > 0 ? "Suspicious" : "Clean";
            string date = attr.TryGetProperty("last_analysis_date", out var d) && d.TryGetInt64(out long unix)
                ? DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("g") : "-";

            return new VirusTotalResult
            {
                Ok = true,
                Status = status,
                Ratio = $"{mal + susp} / {total}",
                LastAnalysis = date,
                Link = link,
                Message = status == "Clean" ? "No engines flagged this file." : $"{mal} malicious, {susp} suspicious detections."
            };
        }
        catch (Exception ex)
        {
            return new VirusTotalResult { Status = "Error", Message = "Network error reaching VirusTotal: " + ex.Message };
        }
    }

    private static int GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out int n) ? n : 0;

    public void Dispose() => _http.Dispose();
}

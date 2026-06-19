namespace ZLimiter.Core.Models;

/// <summary>
/// Local developer API configuration. Disabled by default; binds to loopback only
/// (127.0.0.1) and never opens a port until enabled with a token. To reach the API from
/// another machine, use Remote Administration instead. Only the token hash is stored.
/// </summary>
public sealed class LocalApiSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 48780;
    public string TokenHash { get; set; } = string.Empty;

    public bool HasToken => !string.IsNullOrEmpty(TokenHash);
    public bool ShouldListen => Enabled && HasToken;

    public LocalApiSettings Clone() => (LocalApiSettings)MemberwiseClone();
}

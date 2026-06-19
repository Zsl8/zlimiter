using System.Security.Cryptography;
using System.Text;

namespace ZLimiter.Core.Util;

/// <summary>
/// Token generation + verification for remote administration. Tokens are 256-bit random
/// values shown to the user once; only their SHA-256 hash is persisted. Verification uses
/// a constant-time comparison to avoid timing side-channels.
/// </summary>
public static class TokenAuth
{
    public static string Generate() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty))).ToLowerInvariant();

    public static bool Verify(string? token, string? expectedHash)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(expectedHash)) return false;
        byte[] a = Encoding.UTF8.GetBytes(Hash(token));
        byte[] b = Encoding.UTF8.GetBytes(expectedHash);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}

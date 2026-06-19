using ZLimiter.Core.Models;

namespace ZLimiter.UI.Services;

/// <summary>
/// In-memory per-second rolling history of global + one tracked app's speed, used by
/// the live charts. Fed once per second by the main refresh loop (UI thread) and read
/// by the Statistics page (UI thread), so no locking is needed. Holds the last hour.
/// </summary>
public static class LiveTrafficHistory
{
    public const int Capacity = 3600; // 1 hour at 1 sample/sec

    private static readonly long[] _globalDown = new long[Capacity];
    private static readonly long[] _globalUp = new long[Capacity];
    private static readonly long[] _trackedDown = new long[Capacity];
    private static readonly long[] _trackedUp = new long[Capacity];
    private static int _count;
    private static int _head;            // next write position
    private static string? _trackedPath; // normalized lower-case path being charted

    /// <summary>Starts charting a specific app's path (or null for global only).</summary>
    public static void SetTracked(string? path)
    {
        string? norm = string.IsNullOrWhiteSpace(path) ? null : path.Trim().ToLowerInvariant();
        if (norm == _trackedPath) return;
        _trackedPath = norm;
        Array.Clear(_trackedDown);
        Array.Clear(_trackedUp);
    }

    /// <summary>Appends one second of data from a snapshot.</summary>
    public static void Record(IReadOnlyList<ProcessNetInfo> snapshot)
    {
        long gd = 0, gu = 0, td = 0, tu = 0;
        for (int i = 0; i < snapshot.Count; i++)
        {
            var p = snapshot[i];
            gd += p.DownloadBytesPerSec;
            gu += p.UploadBytesPerSec;
            if (_trackedPath is not null &&
                string.Equals(p.ExecutablePath, _trackedPath, StringComparison.OrdinalIgnoreCase))
            {
                td += p.DownloadBytesPerSec;
                tu += p.UploadBytesPerSec;
            }
        }

        _globalDown[_head] = gd;
        _globalUp[_head] = gu;
        _trackedDown[_head] = td;
        _trackedUp[_head] = tu;
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    public static (double[] Down, double[] Up) GetGlobal(int seconds) => Slice(_globalDown, _globalUp, seconds);
    public static (double[] Down, double[] Up) GetTracked(int seconds) => Slice(_trackedDown, _trackedUp, seconds);

    private static (double[] Down, double[] Up) Slice(long[] down, long[] up, int seconds)
    {
        int n = Math.Min(seconds, _count);
        var d = new double[n];
        var u = new double[n];
        for (int i = 0; i < n; i++)
        {
            int idx = ((_head - n + i) % Capacity + Capacity) % Capacity;
            d[i] = down[idx];
            u[i] = up[idx];
        }
        return (d, u);
    }
}

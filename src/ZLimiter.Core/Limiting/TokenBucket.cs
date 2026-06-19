using System.Diagnostics;

namespace ZLimiter.Core.Limiting;

/// <summary>
/// A classic token-bucket rate limiter. Tokens are bytes. The bucket refills at
/// <see cref="RatePerSec"/> bytes/second up to a burst cap. To send a packet of N
/// bytes we must remove N tokens; if there aren't enough yet, the caller is told
/// how long to wait. This is what turns "capture + re-inject" into a true throttle.
///
/// Not thread-safe; the shaper uses one bucket per direction per rule, accessed
/// from a single worker, with a lock when the rate is reconfigured live.
/// </summary>
public sealed class TokenBucket
{
    private readonly object _gate = new();
    private double _tokens;
    private long _lastRefillTicks;
    private long _ratePerSec;
    private long _burstBytes;

    private static readonly double TicksPerSecond = Stopwatch.Frequency;

    public TokenBucket(long ratePerSec)
    {
        SetRate(ratePerSec);
        _lastRefillTicks = Stopwatch.GetTimestamp();
        _tokens = _burstBytes; // start full so the first packet isn't penalized
    }

    /// <summary>Current cap in bytes/second. 0 means "unlimited" (bucket is bypassed).</summary>
    public long RatePerSec
    {
        get { lock (_gate) return _ratePerSec; }
    }

    /// <summary>
    /// Reconfigures the cap on the fly. Burst is sized to ~250 ms of traffic (min 64 KB)
    /// so throughput stays smooth without letting large bursts blow past the cap.
    /// </summary>
    public void SetRate(long ratePerSec)
    {
        lock (_gate)
        {
            _ratePerSec = Math.Max(0, ratePerSec);
            _burstBytes = Math.Max(64 * 1024, _ratePerSec / 4);
            if (_tokens > _burstBytes) _tokens = _burstBytes;
        }
    }

    /// <summary>
    /// Tries to spend <paramref name="bytes"/> tokens for an outgoing packet.
    /// Returns true if the packet may be sent now. If false, <paramref name="waitMs"/>
    /// is the delay after which it should be retried.
    /// </summary>
    public bool TryConsume(int bytes, out int waitMs)
    {
        lock (_gate)
        {
            if (_ratePerSec <= 0) { waitMs = 0; return true; } // unlimited

            Refill();

            if (_tokens >= bytes)
            {
                _tokens -= bytes;
                waitMs = 0;
                return true;
            }

            double deficit = bytes - _tokens;
            double seconds = deficit / _ratePerSec;
            // Round up to at least 1 ms so the caller actually yields.
            waitMs = Math.Max(1, (int)Math.Ceiling(seconds * 1000.0));
            return false;
        }
    }

    private void Refill()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsedSec = (now - _lastRefillTicks) / TicksPerSecond;
        _lastRefillTicks = now;

        _tokens = Math.Min(_burstBytes, _tokens + elapsedSec * _ratePerSec);
    }
}

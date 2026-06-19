using System.Collections.Concurrent;
using System.Net;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace ZLimiter.Service;

/// <summary>
/// Per-process network accounting via ETW. We subscribe to the kernel
/// Microsoft-Windows-Kernel-Network provider, whose TCP/UDP send/recv events carry
/// the owning ProcessID and a byte count. This is the only supported way to attribute
/// bytes to a PID on Windows (there is no per-process network perf counter).
///
/// The monitor only ACCUMULATES cumulative totals; the worker computes rates by
/// diffing snapshots over time. Requires Administrator (kernel ETW session).
/// </summary>
public sealed class EtwNetworkMonitor : IDisposable
{
    /// <summary>Cumulative byte counters for one process since monitoring began.</summary>
    public sealed class Counters
    {
        public long Received;
        public long Sent;
    }

    /// <summary>
    /// One raw per-connection observation forwarded to the connection tracker.
    /// Kind: 0 = data transfer, 1 = connect (created), 2 = disconnect (closed).
    /// Local/remote are oriented so the local endpoint is always this machine.
    /// </summary>
    public readonly record struct ConnSample(
        int Pid, bool IsTcp,
        IPAddress? LocalAddr, int LocalPort,
        IPAddress? RemoteAddr, int RemotePort,
        int BytesSent, int BytesReceived, byte Kind);

    /// <summary>Optional sink for per-connection samples (set before Start).</summary>
    public Action<ConnSample>? OnConnection;

    private readonly ConcurrentDictionary<int, Counters> _byPid = new();
    private TraceEventSession? _session;
    private Thread? _pump;
    private volatile bool _running;

    public bool IsRunning => _running;
    public string? LastError { get; private set; }

    /// <summary>
    /// Starts the kernel ETW session on a background thread. Returns false (with
    /// LastError set) if not elevated or if the session can't be created.
    /// </summary>
    public bool Start()
    {
        if (_running) return true;

        try
        {
            // A named kernel session. If a stale one survived a crash, TraceEvent
            // reuses/clears it. The name is fixed so we never leak multiple sessions.
            _session = new TraceEventSession("ZLimiterKernelNetMonitor")
            {
                StopOnDispose = true
            };

            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            var kernel = _session.Source.Kernel;

            // TCP — IPv4 (recv: local=daddr; send: local=saddr)
            kernel.TcpIpRecv += d => { Add(d.ProcessID, received: d.size); Data(d.ProcessID, true, d.daddr, d.dport, d.saddr, d.sport, 0, d.size); };
            kernel.TcpIpSend += d => { Add(d.ProcessID, sent: d.size); Data(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, d.size, 0); };
            // TCP — IPv6
            kernel.TcpIpRecvIPV6 += d => { Add(d.ProcessID, received: d.size); Data(d.ProcessID, true, d.daddr, d.dport, d.saddr, d.sport, 0, d.size); };
            kernel.TcpIpSendIPV6 += d => { Add(d.ProcessID, sent: d.size); Data(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, d.size, 0); };
            // UDP — IPv4 (connectionless: created on first sight, closed by idle sweep)
            kernel.UdpIpRecv += d => { Add(d.ProcessID, received: d.size); Data(d.ProcessID, false, d.daddr, d.dport, d.saddr, d.sport, 0, d.size); };
            kernel.UdpIpSend += d => { Add(d.ProcessID, sent: d.size); Data(d.ProcessID, false, d.saddr, d.sport, d.daddr, d.dport, d.size, 0); };
            // UDP — IPv6
            kernel.UdpIpRecvIPV6 += d => { Add(d.ProcessID, received: d.size); Data(d.ProcessID, false, d.daddr, d.dport, d.saddr, d.sport, 0, d.size); };
            kernel.UdpIpSendIPV6 += d => { Add(d.ProcessID, sent: d.size); Data(d.ProcessID, false, d.saddr, d.sport, d.daddr, d.dport, d.size, 0); };

            // TCP lifecycle — explicit created/closed (local=saddr in both)
            kernel.TcpIpConnect += d => Life(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, 1);
            kernel.TcpIpConnectIPV6 += d => Life(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, 1);
            kernel.TcpIpDisconnect += d => Life(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, 2);
            kernel.TcpIpDisconnectIPV6 += d => Life(d.ProcessID, true, d.saddr, d.sport, d.daddr, d.dport, 2);

            _running = true;
            _pump = new Thread(PumpEvents)
            {
                IsBackground = true,
                Name = "ZLimiter-ETW"
            };
            _pump.Start();
            return true;
        }
        catch (Exception ex)
        {
            // Most common cause: not running elevated. Surface it; don't crash.
            LastError = ex.Message;
            _running = false;
            _session?.Dispose();
            _session = null;
            return false;
        }
    }

    private void PumpEvents()
    {
        try
        {
            _session!.Source.Process(); // blocks until the session is disposed
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            _running = false;
        }
    }

    private void Data(int pid, bool tcp, IPAddress? local, int localPort, IPAddress? remote, int remotePort, int sent, int recv)
    {
        var cb = OnConnection;
        if (cb is null || pid <= 0 || remote is null) return;
        cb(new ConnSample(pid, tcp, local, localPort, remote, remotePort, sent, recv, 0));
    }

    private void Life(int pid, bool tcp, IPAddress? local, int localPort, IPAddress? remote, int remotePort, byte kind)
    {
        var cb = OnConnection;
        if (cb is null || pid <= 0 || remote is null) return;
        cb(new ConnSample(pid, tcp, local, localPort, remote, remotePort, 0, 0, kind));
    }

    private void Add(int pid, int received = 0, int sent = 0)
    {
        if (pid <= 0) return;
        var c = _byPid.GetOrAdd(pid, static _ => new Counters());
        if (received != 0) Interlocked.Add(ref c.Received, received);
        if (sent != 0) Interlocked.Add(ref c.Sent, sent);
    }

    /// <summary>Atomic-enough snapshot of cumulative totals for every seen PID.</summary>
    public Dictionary<int, (long Received, long Sent)> SnapshotTotals()
    {
        var result = new Dictionary<int, (long, long)>(_byPid.Count);
        foreach (var kvp in _byPid)
            result[kvp.Key] = (Interlocked.Read(ref kvp.Value.Received), Interlocked.Read(ref kvp.Value.Sent));
        return result;
    }

    /// <summary>Drops counters for a PID that has exited (keeps memory bounded).</summary>
    public void Forget(int pid) => _byPid.TryRemove(pid, out _);

    public void Dispose()
    {
        _running = false;
        try { _session?.Dispose(); } catch { /* already torn down */ }
        _session = null;
    }
}

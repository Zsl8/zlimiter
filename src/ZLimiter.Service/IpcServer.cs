using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ZLimiter.Core.Ipc;

namespace ZLimiter.Service;

/// <summary>
/// Hosts the local named pipe the UI connects to. The pipe is machine-local only
/// (never a network endpoint) and ACL'd so a normal-user UI can reach the elevated
/// service. Each accepted connection is serviced on its own task and may carry many
/// request/response round-trips.
/// </summary>
public sealed class IpcServer
{
    private readonly Func<IpcRequest, CallerContext, IpcResponse> _handler;
    private readonly ILoggerLike _log;
    private const int MaxConcurrentListeners = 4;

    public IpcServer(Func<IpcRequest, CallerContext, IpcResponse> handler, ILoggerLike log)
    {
        _handler = handler;
        _log = log;
    }

    public Task RunAsync(CancellationToken ct)
    {
        var listeners = new Task[MaxConcurrentListeners];
        for (int i = 0; i < MaxConcurrentListeners; i++)
            listeners[i] = ListenLoopAsync(ct);
        return Task.WhenAll(listeners);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServerStream();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await ServiceClientAsync(server, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("IPC listener error", ex);
                await Task.Delay(250, ct).ContinueWith(_ => { }, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                try { server?.Dispose(); } catch { /* ignore */ }
            }
        }
    }

    private async Task ServiceClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        while (server.IsConnected && !ct.IsCancellationRequested)
        {
            IpcRequest? request;
            try
            {
                request = await IpcCodec.ReadMessageAsync<IpcRequest>(server, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException)
            {
                break; // client went away or sent garbage; recycle the listener
            }

            if (request is null) break; // clean disconnect

            IpcResponse response;
            try
            {
                response = _handler(request, GetCaller(server));
            }
            catch (Exception ex)
            {
                _log.Error("IPC handler threw", ex);
                response = IpcResponse.Fail(ex.Message);
            }

            try
            {
                await IpcCodec.WriteMessageAsync(server, response, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Identifies the connected client by impersonating it and reading its Windows token.
    /// A member of the local Administrators group counts as admin even when the UI runs
    /// un-elevated (the group SID is still present, just deny-only). Fails closed: any
    /// error yields an unknown, non-admin caller.
    /// </summary>
    private static CallerContext GetCaller(NamedPipeServerStream server)
    {
        try
        {
            CallerContext ctx = CallerContext.Unknown;
            server.RunAsClient(() =>
            {
                using var id = WindowsIdentity.GetCurrent();
                var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                bool admin = id.User is not null && id.User.Equals(systemSid);
                if (!admin && id.Groups is not null)
                {
                    foreach (var g in id.Groups)
                        if (g.Equals(adminSid)) { admin = true; break; }
                }
                ctx = new CallerContext(admin, id.Name ?? string.Empty, false);
            });
            return ctx;
        }
        catch
        {
            return CallerContext.Unknown;
        }
    }

    /// <summary>
    /// Builds an ACL'd server stream. Authenticated users get read/write so the UI
    /// (normal user) can connect to the SYSTEM/admin service. Nothing is exposed
    /// beyond the local machine.
    /// </summary>
    private static NamedPipeServerStream CreateServerStream()
    {
        var security = new PipeSecurity();

        // Authenticated users: connect + read + write.
        var users = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        security.AddAccessRule(new PipeAccessRule(
            users,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        // Administrators + the creating account: full control.
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            IpcConstants.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: security);
    }
}

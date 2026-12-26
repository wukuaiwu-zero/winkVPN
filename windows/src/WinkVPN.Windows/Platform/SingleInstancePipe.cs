using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace WinkVPN.Windows.Platform;

public sealed class SingleInstancePipe : IDisposable
{
    private const string PipeName = "WinkVPN-Native-SingleInstance-v1";
    private readonly CancellationTokenSource _cts = new();

    public static bool TrySignalExistingInstance(bool showWindow = true)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(350);
            var msg = Encoding.UTF8.GetBytes(showWindow ? "SHOW" : "PING");
            client.Write(msg, 0, msg.Length);
            client.Flush();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Pipe exists under another elevation token — an instance is already running.
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task WaitUntilReleasedAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (!TrySignalExistingInstance(showWindow: false))
                return;
            try { await Task.Delay(200, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void StartListening(Action onShowRequested)
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = CreateServerStream();
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    readCts.CancelAfter(TimeSpan.FromSeconds(1));
                    var buf = new byte[16];
                    var n = await server.ReadAsync(buf, readCts.Token).ConfigureAwait(false);
                    if (n > 0)
                    {
                        var cmd = Encoding.UTF8.GetString(buf, 0, n).Trim();
                        if (cmd.Equals("SHOW", StringComparison.OrdinalIgnoreCase))
                            onShowRequested();
                    }
                }
                catch (OperationCanceledException)
                {
                    if (_cts.IsCancellationRequested) break;
                }
                catch
                {
                    try { await Task.Delay(500, _cts.Token).ConfigureAwait(false); } catch { break; }
                }
            }
        });
    }

    private static NamedPipeServerStream CreateServerStream()
    {
        try
        {
            // Grant current user's SID ReadWrite so non-elevated launches can signal an elevated Admin instance.
            var security = new PipeSecurity();
            using var id = WindowsIdentity.GetCurrent();
            var sid = id.User ?? new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(
                PipeName,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                security);
        }
        catch
        {
            return new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}

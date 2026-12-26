using System.IO.Pipes;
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
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    var buf = new byte[16];
                    var n = await server.ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                    if (n > 0)
                    {
                        var cmd = Encoding.UTF8.GetString(buf, 0, n).Trim();
                        if (cmd.Equals("SHOW", StringComparison.OrdinalIgnoreCase))
                            onShowRequested();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(500, _cts.Token).ConfigureAwait(false); } catch { break; }
                }
            }
        });
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}

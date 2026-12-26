using WinkVPN.Core.Models;
using WinkVPN.Core.Stun;

namespace WinkVPN.Core.Runner;

public sealed class HealthMonitor : IDisposable
{
    private readonly object _lock = new();
    private readonly HealthSnapshot _health;
    private readonly CancellationTokenSource _cts = new();
    private int _stopped;

    private HealthMonitor(string tag, bool hasRelay)
    {
        _health = new HealthSnapshot
        {
            Tag = tag,
            Source = hasRelay ? "stun" : "http",
            State = "pending",
        };
    }

    public static void RecordSample(HealthSnapshot h, DateTimeOffset at, long ms, bool ok)
    {
        if (!ok) ms = 0;
        h.RttMs = ms;
        h.History.Add(new HealthPoint { At = at.ToUnixTimeMilliseconds(), RttMs = ms, Ok = ok });
        if (h.History.Count > 60)
            h.History.RemoveAt(0);

        var start = Math.Max(0, h.History.Count - 10);
        var count = h.History.Count - start;
        long okCount = 0, sum = 0, delta = 0, last = 0;
        for (var i = start; i < h.History.Count; i++)
        {
            var p = h.History[i];
            if (!p.Ok) continue;
            if (okCount > 0) delta += Math.Abs(p.RttMs - last);
            sum += p.RttMs;
            last = p.RttMs;
            okCount++;
        }

        h.AvgMs = sum / Math.Max(okCount, 1);
        h.JitterMs = delta / Math.Max(okCount - 1, 1);
        h.LossRate = Math.Round(1000.0 * (1.0 - (double)okCount / count)) / 10.0;
        h.History[^1].LossRate = h.LossRate;

        h.State = "good";
        if (!ok || h.LossRate >= 50.0)
        {
            h.State = "bad";
            h.BadStreak++;
        }
        else
        {
            h.BadStreak = 0;
            if (h.LossRate >= 10.0 || h.JitterMs >= 30 || ms >= 170)
                h.State = "warn";
        }
    }

    public static HealthMonitor Start(
        SingBoxRunner runner,
        string tag,
        string? relayHost,
        int relayPort,
        Action<HealthMonitor>? onDegraded)
    {
        var hasRelay = !string.IsNullOrEmpty(relayHost) && relayPort > 0;
        var monitor = new HealthMonitor(tag, hasRelay);
        var doneTask = runner.DoneTask;
        // Capture token synchronously before launching tasks so Stop/Dispose never races with _cts.Token.
        var ct = monitor._cts.Token;

        // Cancelable doneTask watcher — exits cleanly when monitor is replaced during node switch.
        _ = Task.Run(async () =>
        {
            try { await doneTask.WaitAsync(ct).ConfigureAwait(false); } catch { }
            monitor.Stop();
        });

        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
                for (var i = 0; !ct.IsCancellationRequested; i++)
                {
                    CancellationTokenSource sampleCts;
                    try { sampleCts = CancellationTokenSource.CreateLinkedTokenSource(ct); }
                    catch (ObjectDisposedException) { break; }

                    using (sampleCts)
                    {
                        sampleCts.CancelAfter(3200);

                        var httpDue = !hasRelay || i % 5 == 0;
                        var delay = 0;
                        long ms = 0;
                        var ok = false;

                        Task? httpTask = null;
                        if (httpDue)
                        {
                            httpTask = Task.Run(async () =>
                            {
                                try { delay = await runner.TestDelayAsync(tag, sampleCts.Token).ConfigureAwait(false); }
                                catch { delay = 0; }
                            }, sampleCts.Token);
                        }

                        if (hasRelay)
                        {
                            try
                            {
                                ms = await StunProber.QuickRttAsync(relayHost!, relayPort, StunProber.DefaultServers[i % 2], sampleCts.Token).ConfigureAwait(false);
                                ok = ms > 0;
                            }
                            catch
                            {
                                ms = 0;
                                ok = false;
                            }
                        }

                        if (httpTask is not null)
                        {
                            try { await httpTask.ConfigureAwait(false); } catch { }
                        }

                        if (ct.IsCancellationRequested) break;

                        if (!hasRelay)
                        {
                            ms = delay;
                            ok = delay > 0;
                        }

                        int bad;
                        lock (monitor._lock)
                        {
                            if (httpDue) monitor._health.HttpMs = delay;
                            RecordSample(monitor._health, DateTimeOffset.UtcNow, ms, ok);
                            bad = monitor._health.BadStreak;
                        }

                        if (hasRelay && bad >= 3 && onDegraded is not null)
                            onDegraded(monitor);
                    }

                    try
                    {
                        if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) break;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                monitor._cts.Dispose();
            }
        });

        return monitor;
    }

    public HealthSnapshot Snapshot()
    {
        lock (_lock)
        {
            return _health.Clone();
        }
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
    }

    // Disposal of _cts is owned by the polling loop's finally block to prevent ObjectDisposedException races.
    public void Dispose() => Stop();
}

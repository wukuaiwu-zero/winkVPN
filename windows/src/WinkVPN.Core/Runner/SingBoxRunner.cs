using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinkVPN.Core.Config;
using WinkVPN.Core.Models;
using WinkVPN.Core.Stun;

namespace WinkVPN.Core.Runner;

public interface IProcessSupervisor
{
    Action StartManagedCore(Process process);
    bool TryGracefulInterrupt(Process process);
}

public sealed class DefaultProcessSupervisor : IProcessSupervisor
{
    public Action StartManagedCore(Process process)
    {
        if (!process.Start())
            throw new InvalidOperationException("启动 sing-box 进程失败");
        return () => { };
    }

    public bool TryGracefulInterrupt(Process process) => false;
}

public sealed partial class SingBoxRunner
{
    private const int MaxLogLines = 250;

    [GeneratedRegex(@"\x1b\[[0-9;]*[a-zA-Z]")]
    private static partial Regex AnsiRegex();

    private readonly object _lock = new();
    private readonly string _singBoxPath;
    private readonly string _dataDir;
    private readonly IProcessSupervisor _supervisor;
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly HttpClient SharedStreamClient = new(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly HttpClient SharedConsoleClient = new(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromMilliseconds(1500) };
    private readonly List<string> _logs = [];

    private Process? _proc;
    private bool _running;
    private bool _stopping;
    private bool _failed;
    private string _crashHeader = "";
    private DateTimeOffset _startedAt;
    private int _clashApiPort;
    private TaskCompletionSource _doneTcs = CreateCompletedTcs();
    private CancellationTokenSource? _watchCts;
    private TrafficStats _traffic = new();
    private ConsoleStats? _console;
    private ConsoleStats? _lastConsole;

    public string CorePath => _singBoxPath;

    public SingBoxRunner(string singBoxPath, string dataDir, IProcessSupervisor? supervisor = null)
    {
        _singBoxPath = singBoxPath;
        _dataDir = dataDir;
        _supervisor = supervisor ?? new DefaultProcessSupervisor();
    }

    private static TaskCompletionSource CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.TrySetResult();
        return tcs;
    }

    public Task StartAsync(byte[] cfgJson, int clashApiPort, CancellationToken ct = default) =>
        StartGatewayAsync(cfgJson, clashApiPort, "", ct);

    public async Task StartGatewayAsync(byte[] cfgJson, int clashApiPort, string consoleIp, CancellationToken ct = default)
    {
        bool wasRunning;
        lock (_lock) wasRunning = _running;
        if (wasRunning)
            await StopAsync().ConfigureAwait(false);

        if (string.IsNullOrEmpty(_singBoxPath))
            throw new InvalidOperationException("未配置 sing-box 内核路径");

        Directory.CreateDirectory(_dataDir);
        var cfgPath = Path.Combine(_dataDir, "runtime-config.json");
        await File.WriteAllBytesAsync(cfgPath, cfgJson, ct).ConfigureAwait(false);

        // Verify config before spawning.
        var workDir = Path.GetDirectoryName(_singBoxPath) ?? _dataDir;
        using (var check = new Process())
        {
            check.StartInfo = new ProcessStartInfo
            {
                FileName = _singBoxPath,
                Arguments = $"check -c \"{cfgPath}\"",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            check.Start();
            var stdOutTask = check.StandardOutput.ReadToEndAsync(ct);
            var stdErrTask = check.StandardError.ReadToEndAsync(ct);
            try
            {
                await check.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                try { check.Kill(entireProcessTree: true); } catch { }
                throw;
            }
            if (check.ExitCode != 0)
            {
                var errOut = ((await stdErrTask.ConfigureAwait(false)) + "\n" + (await stdOutTask.ConfigureAwait(false))).Trim();
                throw new InvalidOperationException($"配置校验失败 (code={check.ExitCode}): {errOut}");
            }
        }

        var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _singBoxPath,
                Arguments = $"run -c \"{cfgPath}\"",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
            EnableRaisingEvents = true,
        };

        Action release;
        try
        {
            release = _supervisor.StartManagedCore(proc);
        }
        catch (Exception ex)
        {
            proc.Dispose();
            throw new InvalidOperationException($"启动 sing-box 失败: {ex.Message}", ex);
        }

        var watchCts = new CancellationTokenSource();
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_lock)
        {
            _proc = proc;
            _running = true;
            _stopping = false;
            _failed = false;
            _crashHeader = "";
            _startedAt = DateTimeOffset.UtcNow;
            _clashApiPort = clashApiPort;
            _doneTcs = doneTcs;
            _watchCts = watchCts;
            _traffic = new TrafficStats();
            _console = null;
            _lastConsole = null;
            AppendLogLocked($"[WinkVPN] sing-box 已启动 (PID={proc.Id})");
        }

        var outTask = ConsumeStreamAsync(proc.StandardOutput);
        var errTask = ConsumeStreamAsync(proc.StandardError);
        _ = WatchTrafficAsync(watchCts.Token, clashApiPort);
        if (!string.IsNullOrEmpty(consoleIp))
            _ = WatchConsoleAsync(watchCts.Token, clashApiPort, consoleIp);
        _ = WaitProcessAsync(proc, outTask, errTask, doneTcs, release);

        try
        {
            await Task.Delay(450, ct).ConfigureAwait(false);
        }
        catch
        {
            try { await StopAsync().ConfigureAwait(false); } catch { }
            throw;
        }
        if (!IsRunning)
        {
            await Task.WhenAny(doneTcs.Task, Task.Delay(500, ct)).ConfigureAwait(false);
            var detail = LastErrorLine();
            throw new InvalidOperationException(!string.IsNullOrEmpty(detail)
                ? $"sing-box 启动失败: {detail}"
                : "sing-box 启动后立即退出，请检查日志或确认是否拥有管理员权限");
        }
    }

    public async Task StopAsync()
    {
        Process? proc;
        Task doneTask;
        CancellationTokenSource? watchCts;
        lock (_lock)
        {
            if (!_running || _proc is null)
            {
                _running = false;
                _startedAt = default;
                return;
            }
            proc = _proc;
            doneTask = _doneTcs.Task;
            watchCts = _watchCts;
            _stopping = true;
            AppendLogLocked("[WinkVPN] 正在停止 sing-box...");
        }

        try { watchCts?.Cancel(); } catch { }

        if (_supervisor.TryGracefulInterrupt(proc))
        {
            if (await Task.WhenAny(doneTask, Task.Delay(4000)).ConfigureAwait(false) == doneTask)
                return;
        }

        try { proc.Kill(entireProcessTree: true); } catch { }
        if (await Task.WhenAny(doneTask, Task.Delay(2000)).ConfigureAwait(false) != doneTask)
            throw new TimeoutException("等待 sing-box 退出超时");
    }

    public Task DoneTask { get { lock (_lock) return _doneTcs.Task; } }
    public bool IsRunning { get { lock (_lock) return _running; } }
    public bool Failed { get { lock (_lock) return _failed; } }
    public long StartedAtUnixMs { get { lock (_lock) return _running && _startedAt != default ? _startedAt.ToUnixTimeMilliseconds() : 0; } }
    public TrafficStats Traffic { get { lock (_lock) return new TrafficStats { UpBps = _traffic.UpBps, DownBps = _traffic.DownBps }; } }
    public ConsoleStats? Console { get { lock (_lock) return _console; } }
    public ConsoleStats? LastConsole { get { lock (_lock) return _lastConsole; } }
    public List<string> Logs { get { lock (_lock) return [.. _logs]; } }

    public string LastErrorLine()
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_crashHeader)) return _crashHeader;
            var startIdx = 0;
            for (var i = _logs.Count - 1; i >= 0; i--)
            {
                if (_logs[i].Contains("[WinkVPN] sing-box 已启动"))
                {
                    startIdx = i + 1;
                    break;
                }
            }

            string fallbackCore = "", fallbackAny = "";
            for (var i = _logs.Count - 1; i >= startIdx; i--)
            {
                var line = StripAnsi(_logs[i]).Trim();
                if (string.IsNullOrEmpty(line)) continue;
                if (string.IsNullOrEmpty(fallbackAny)) fallbackAny = line;
                if (line.StartsWith("[WinkVPN]")) continue;
                if (string.IsNullOrEmpty(fallbackCore)) fallbackCore = line;
                var upper = line.ToUpperInvariant();
                if (upper.Contains("FATAL") || upper.Contains("ERROR")) return line;
            }
            return !string.IsNullOrEmpty(fallbackCore) ? fallbackCore : fallbackAny;
        }
    }

    public async Task SwitchSelectorAsync(string selector, string tag, CancellationToken ct = default)
    {
        if (selector != "proxy" && selector != "download_proxy")
            throw new ArgumentException("未知线路组");

        int port;
        bool running;
        lock (_lock)
        {
            running = _running;
            port = _clashApiPort;
        }
        if (!running || port <= 0)
            throw new InvalidOperationException("加速尚未启动");

        var payload = JsonSerializer.Serialize(new { name = tag });
        using var req = new HttpRequestMessage(HttpMethod.Put, $"http://127.0.0.1:{port}/proxies/{selector}")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var resp = await SharedHttpClient.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException($"切换节点失败 HTTP {(int)resp.StatusCode}: {body.Trim()}");
        }
        AppendLog($"[WinkVPN] {selector} 已切换节点: {tag}");
    }

    public async Task<int> TestDelayAsync(string tag, CancellationToken ct = default)
    {
        int port;
        bool running;
        lock (_lock)
        {
            running = _running;
            port = _clashApiPort;
        }
        if (!running || port <= 0)
            throw new InvalidOperationException("请先启动加速后再测速");

        var escaped = Uri.EscapeDataString(tag);
        var url = $"http://127.0.0.1:{port}/proxies/{escaped}/delay?timeout=5000&url={Uri.EscapeDataString("https://www.gstatic.com/generate_204")}";
        using var resp = await SharedHttpClient.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("delay", out var delayEl) ? delayEl.GetInt32() : 0;
    }

    public async Task<int> ProbeNodeAsync(ProxyNode node, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var dir = Path.Combine(_dataDir, $"probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var apiPort = ReserveEphemeralPort();
            var cfg = GatewayConfigBuilder.BuildProxyConfig(new ProxyOptions
            {
                Nodes = [node],
                SelectedTag = node.Tag,
                ClashApiPort = apiPort,
                ProbeOnly = true,
                LogLevel = "warn",
            });
            var probe = new SingBoxRunner(_singBoxPath, dir, _supervisor);
            try
            {
                await probe.StartAsync(cfg, apiPort, ct).ConfigureAwait(false);
                return await probe.TestDelayAsync(node.Tag, ct).ConfigureAwait(false);
            }
            finally
            {
                try { await probe.StopAsync().ConfigureAwait(false); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    public static int GameScore(ProxyNode node, RouteRating r, string mapping, int history)
    {
        if (!node.SupportsUdp || r.Responses < 2 || r.RttMs <= 0) return 0;
        var score = 55 * Math.Min(3, r.Responses) / 3
            + Math.Max(0, 20 - (int)(r.RttMs / 10))
            + Math.Max(0, 12 - (int)(r.JitterMs / 4));
        score += mapping switch
        {
            "NAT A" => 6,
            "NAT B" => 4,
            "NAT D" => 1,
            _ => 0,
        };
        if (node.Type.ToLowerInvariant() is "tuic" or "hysteria2" or "wireguard")
            score += 3;
        return score + Math.Min(4, Math.Max(0, history));
    }

    public async Task<RouteRating> EvaluateAsync(ProxyNode node, bool game, long speed, int history, CancellationToken ct)
    {
        var result = new RouteRating { Tag = node.Tag, Hint = "本次未测通" };
        if (!game)
        {
            try
            {
                var ms = await ProbeNodeAsync(node, ct).ConfigureAwait(false);
                if (ms <= 0) return result;
                result.HttpMs = ms;
                result.SpeedBps = speed;
                result.Score = Math.Max(1, 40 - ms / 10);
                result.Hint = "仅测 HTTP 可达性，暂无持续下载样本";
                if (speed > 0)
                {
                    result.Score = 60 + Math.Min(40, (int)(speed / 250_000));
                    result.Hint = "参考主机持续下载均速";
                }
            }
            catch { }
            return result;
        }

        if (!node.SupportsUdp)
        {
            result.Hint = "不支持 UDP";
            return result;
        }
        if (ct.IsCancellationRequested) return result;

        var dir = Path.Combine(_dataDir, $"line-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var (apiPort, proxyPort) = ReserveDistinctEphemeralPorts();
            var cfg = GatewayConfigBuilder.BuildGatewayConfig(new GatewayOptions
            {
                Nodes = [node],
                SelectedTag = node.Tag,
                ProxyPort = proxyPort,
                ClashApiPort = apiPort,
                LogLevel = "warn",
            });
            var probe = new SingBoxRunner(_singBoxPath, dir, _supervisor);
            try
            {
                try
                {
                    await probe.StartAsync(cfg, apiPort, ct).ConfigureAwait(false);
                }
                catch
                {
                    return result;
                }

                var h = new HealthSnapshot();
                for (var i = 0; i < 3; i++)
                {
                    using var sCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sCts.CancelAfter(1400);
                    try
                    {
                        var ms = await StunProber.QuickRttAsync("127.0.0.1", proxyPort, StunProber.DefaultServers[i % 2], sCts.Token).ConfigureAwait(false);
                        HealthMonitor.RecordSample(h, DateTimeOffset.UtcNow, ms, true);
                        result.Responses++;
                    }
                    catch
                    {
                        HealthMonitor.RecordSample(h, DateTimeOffset.UtcNow, 0, false);
                    }
                }
                result.RttMs = h.AvgMs;
                result.JitterMs = h.JitterMs;
                result.Hint = $"UDP {result.Responses}/3 次响应";
                var mapping = "";
                if (result.Responses >= 2)
                {
                    using var natCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    natCts.CancelAfter(2800);
                    var nat = await StunProber.TestViaSocks5Async("127.0.0.1", proxyPort, StunProber.DefaultServers[..2], natCts.Token).ConfigureAwait(false);
                    if (nat.SupportsUdp) mapping = nat.NatType;
                    result.Hint += $" · 平均 {result.RttMs} ms · 抖动 {result.JitterMs} ms";
                }
                else
                {
                    result.Hint += " · 样本不足";
                }
                result.Score = GameScore(node, result, mapping, history);
                return result;
            }
            finally
            {
                try { await probe.StopAsync().ConfigureAwait(false); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    public HealthMonitor MonitorLine(string tag, string? relayHost, int relayPort, Action<HealthMonitor>? onDegraded) =>
        HealthMonitor.Start(this, tag, relayHost, relayPort, onDegraded);

    public void AppendLog(string line)
    {
        lock (_lock) AppendLogLocked(line);
    }

    private void AppendLogLocked(string line)
    {
        if (string.IsNullOrEmpty(_crashHeader) && (line.StartsWith("panic:") || line.StartsWith("fatal error:") || line.StartsWith("runtime: program exceeds")))
            _crashHeader = line;
        if (_logs.Count >= MaxLogLines) _logs.RemoveAt(0);
        _logs.Add(line);
    }

    private async Task ConsumeStreamAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                AppendLog(StripAnsi(line));
        }
        catch { }
    }

    private async Task WaitProcessAsync(Process proc, Task outTask, Task errTask, TaskCompletionSource doneTcs, Action release)
    {
        try
        {
            await proc.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            var exitCode = -1;
            try { exitCode = proc.ExitCode; } catch { }
            try { release(); } catch { }
            try { proc.Dispose(); } catch { }

            CancellationTokenSource? watchToDispose = null;
            lock (_lock)
            {
                if (_proc == proc)
                {
                    _running = false;
                    _failed = !_stopping;
                    if (_failed && !string.IsNullOrEmpty(_crashHeader))
                        AppendLogLocked("[WinkVPN] 内核异常摘要 " + _crashHeader);
                    _startedAt = default;
                    _traffic = new TrafficStats();
                    _console = null;
                    watchToDispose = _watchCts;
                    _watchCts = null;
                    AppendLogLocked(exitCode == 0
                        ? "[WinkVPN] sing-box 进程已正常退出"
                        : $"[WinkVPN] sing-box 进程已退出 (exit={exitCode})");
                }
            }
            if (watchToDispose is not null)
            {
                try { watchToDispose.Cancel(); } catch { }
                // Give watch tasks a brief window to observe cancellation before disposing CTS.
                _ = Task.Delay(250).ContinueWith(_ => { try { watchToDispose.Dispose(); } catch { } });
            }
            doneTcs.TrySetResult();
        }
    }

    private async Task WatchTrafficAsync(CancellationToken ct, int port)
    {
        var url = $"http://127.0.0.1:{port}/traffic";
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var resp = await SharedStreamClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) { await Task.Delay(800, ct).ConfigureAwait(false); continue; }
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream);
                while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var up = doc.RootElement.TryGetProperty("up", out var u) ? u.GetInt64() : 0;
                    var down = doc.RootElement.TryGetProperty("down", out var d) ? d.GetInt64() : 0;
                    lock (_lock)
                    {
                        if (!ct.IsCancellationRequested)
                            _traffic = new TrafficStats { UpBps = up, DownBps = down };
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                try { await Task.Delay(800, ct).ConfigureAwait(false); } catch { return; }
            }
        }
    }

    private async Task WatchConsoleAsync(CancellationToken ct, int port, string ip)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var url = $"http://127.0.0.1:{port}/connections";
        Dictionary<string, ByteCounters>? previous = null;
        DateTimeOffset last = default;
        var peaks = new Dictionary<string, long>(StringComparer.Ordinal);
        ConsoleStats? lastStats = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) return;
            }
            catch (OperationCanceledException) { return; }

            ConsoleStats? stats = null;
            try
            {
                using var resp = await SharedConsoleClient.GetAsync(url, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var data = await JsonSerializer.DeserializeAsync<ClashConnectionsResponse>(s, WinkJson.Compact, ct).ConfigureAwait(false);
                    if (data?.Connections is not null)
                    {
                        var now = DateTimeOffset.UtcNow;
                        var interval = last == default ? TimeSpan.Zero : now - last;
                        (stats, previous) = ConsoleMeter.MeasureConsole(ip, data.Connections, previous, interval, peaks);
                        ConsoleMeter.Record(stats, now, lastStats);
                        lastStats = stats;
                        last = now;
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch { }

            lock (_lock)
            {
                if (!ct.IsCancellationRequested)
                {
                    _console = stats;
                    if (stats is not null) _lastConsole = stats;
                }
            }
        }
    }

    private static int ReserveEphemeralPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static (int First, int Second) ReserveDistinctEphemeralPorts()
    {
        using var l1 = new TcpListener(IPAddress.Loopback, 0);
        using var l2 = new TcpListener(IPAddress.Loopback, 0);
        l1.Start();
        l2.Start();
        var p1 = ((IPEndPoint)l1.LocalEndpoint).Port;
        var p2 = ((IPEndPoint)l2.LocalEndpoint).Port;
        l1.Stop();
        l2.Stop();
        return (p1, p2);
    }

    private static string StripAnsi(string s) => s.Contains('\x1b') ? AnsiRegex().Replace(s, "") : s;
}

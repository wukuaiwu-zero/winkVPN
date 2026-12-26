using System.Net;
using System.Net.Sockets;
using WinkVPN.Core.Config;
using WinkVPN.Core.Gateway;
using WinkVPN.Core.Models;
using WinkVPN.Core.Runner;
using WinkVPN.Core.Storage;
using WinkVPN.Core.Stun;
using WinkVPN.Core.Sub;

namespace WinkVPN.Core.Server;

public sealed class WinkApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class SettingsUpdateRequest
{
    public string? Mode { get; set; }
    public string? CustomSwitchIp { get; set; }
    public bool HasCustomSwitchIp { get; set; }
    public string? ConsoleMac { get; set; }
    public string? DownloadTag { get; set; }
    public bool HasDownloadTag { get; set; }
    public bool? SplitDownload { get; set; }
    public string? ScenePreset { get; set; }
    public bool? AutoFailover { get; set; }
    public string? Game { get; set; }
    public bool HasGame { get; set; }
    public List<string>? Favorites { get; set; }
    public string? Theme { get; set; }
}

public sealed class WinkController
{
    private static readonly string[] ValidPresets = ["balanced", "eshop_fast", "p2p_strict", "global"];
    private static readonly string[] ValidGames = ["", "eshop", "update", "hunter", "dance", "kart", "play"];

    private readonly SemaphoreSlim _ops = new(1, 1);
    private readonly SemaphoreSlim _probeLock = new(1, 1);
    private readonly object _mu = new();
    private readonly object _autoMu = new();

    private readonly SettingsStore _store;
    private readonly SingBoxRunner _runner;
    private readonly IGatewayManager _gateway;
    private readonly ConflictMonitor _conflictMonitor = new();
    private readonly Action<bool, string>? _onState;
    private readonly Action? _onExit;

    private readonly string _recoveryNote;
    private bool _closing;
    private NetInfo? _activeLan;
    private NatResult? _lastNat;
    private bool _dnsPortBusy;
    private string _dnsNote = "";
    private string _pendingRemoteIp = "";

    private HealthMonitor? _health;
    private string _failNote = "";
    private bool _failWaiting;
    private bool _locked;
    private DateTimeOffset _cooldown = DateTimeOffset.MinValue;
    private List<BackupCandidate> _candidates = [];
    private Dictionary<string, SessionLine>? _sessionLines;
    private RouteHint _lastRoute = new();

    private ConsolePresence _presence = new();
    private IdleTimer _idle = new();
    private bool _downloadWatch;
    private int _idleSeconds;
    private string _automationNote = "";

    private DateTimeOffset _autoChecked = DateTimeOffset.MinValue;
    private bool _autoEnabled;

    public event Action? StateChanged;

    public SettingsStore Store => _store;
    public SingBoxRunner Runner => _runner;
    public IGatewayManager Gateway => _gateway;

    public WinkController(
        SettingsStore store,
        SingBoxRunner runner,
        IGatewayManager gateway,
        Action<bool, string>? onState = null,
        Action? onExit = null)
    {
        _store = store;
        _runner = runner;
        _gateway = gateway;
        _onState = onState;
        _onExit = onExit;

        _recoveryNote = gateway.Recover(store.DataDir, runner.CorePath);
        if (!string.IsNullOrEmpty(_recoveryNote))
            runner.AppendLog("[WinkVPN] " + _recoveryNote);
    }

    private void NotifyStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    private bool GetCachedAutoStart()
    {
        lock (_autoMu)
        {
            if (DateTimeOffset.UtcNow - _autoChecked > TimeSpan.FromSeconds(30))
            {
                _autoEnabled = _gateway.IsAutoStartEnabled();
                _autoChecked = DateTimeOffset.UtcNow;
            }
            return _autoEnabled;
        }
    }

    public StatusResponse GetStatus()
    {
        var snap = _store.GetSnapshot();
        var st = snap.Settings;
        var sanitizedNodes = snap.SanitizedNodes;
        var running = _runner.IsRunning;
        var stats = _runner.Console;

        NatResult? natCopy = null;
        NetInfo? active;
        string automationNote;
        int idleSeconds;
        bool downloadWatch;
        HealthSnapshot? health = null;
        var failNote = "";
        var locked = false;
        var dnsPortBusy = false;
        var dnsNote = "";

        lock (_mu)
        {
            active = _activeLan?.Clone();
            automationNote = _automationNote;
            idleSeconds = _idleSeconds;
            downloadWatch = _downloadWatch;
            if (running && _health is not null)
            {
                health = _health.Snapshot();
                failNote = _failNote;
                locked = _locked || IsGameLocked(st) || IsUdpProtected(stats);
                if (health.Tag != st.SelectedTag) health = null;
                if (health is not null && health.BadStreak == 0 && _failWaiting) failNote = "";
            }
            if (running && _lastNat is not null)
                natCopy = _lastNat.Clone();
            if (running)
            {
                dnsPortBusy = _dnsPortBusy;
                dnsNote = _dnsNote;
            }
        }

        NetInfo netInfo;
        string? consoleErr = null;
        if (running && active is not null)
        {
            netInfo = active;
        }
        else
        {
            try { netInfo = _gateway.InspectLan(); }
            catch { netInfo = new NetInfo { IsAdmin = _gateway.IsAdmin, Platform = "windows" }; }

            var (resolved, _, err) = ResolveConsole(netInfo, st);
            consoleErr = err;
            if (!string.IsNullOrEmpty(resolved))
                netInfo.SuggestedNsIp = resolved;
        }

        var link = _gateway.InspectLink(netInfo, running && st.Mode != WinkModes.DownloadProxy);
        var issues = _conflictMonitor.Check(_gateway, netInfo, link, running, st.Mode == WinkModes.DownloadProxy, false);
        if (!string.IsNullOrEmpty(consoleErr))
        {
            issues.Add(new ConflictItem { Code = "console_identity", Level = "block", Reason = consoleErr });
        }
        if (dnsPortBusy)
        {
            issues.Add(new ConflictItem { Code = "dns", Level = "warn", Reason = "DNS 使用备用路径", Advice = dnsNote });
        }

        return new StatusResponse
        {
            IdleSeconds = idleSeconds,
            DownloadWatch = downloadWatch,
            Automation = st.Automation,
            AutomationNote = string.IsNullOrEmpty(automationNote) ? null : automationNote,
            Learned = LearnedRoutes(st),
            QuickConfig = QuickConfigFor(st),
            RecoveryNote = string.IsNullOrEmpty(_recoveryNote) ? null : _recoveryNote,
            Sessions = st.Sessions,
            DownloadTag = st.DownloadTag,
            SplitDownload = st.SplitDownload,
            ScenePreset = st.ScenePreset,
            Game = st.Game,
            AutoFailover = st.AutoFailover,
            Favorites = st.Favorites,
            SwitchDns = st.Mode == WinkModes.DownloadProxy ? "" : WinkModes.SwitchFallbackDns,
            Health = health,
            FailoverNote = string.IsNullOrEmpty(failNote) ? null : failNote,
            LineLocked = locked,
            Link = link,
            Conflicts = issues.Count > 0 ? issues : null,
            CoreFailed = _runner.Failed,
            Running = running,
            StartedAt = _runner.StartedAtUnixMs,
            HasSubscription = !string.IsNullOrEmpty(st.SubUrl),
            CustomSwitchIp = st.CustomSwitchIp,
            ConsoleBound = !string.IsNullOrEmpty(st.ConsoleMac),
            SubFormat = st.SubFormat,
            LastUpdated = st.LastUpdated,
            SelectedTag = st.SelectedTag,
            Mode = st.Mode,
            HttpPort = st.HttpPort,
            ProxyPort = st.ProxyPort,
            AutoStart = GetCachedAutoStart(),
            Nodes = sanitizedNodes,
            Console = stats,
            Traffic = _runner.Traffic,
            Net = netInfo,
            Nat = natCopy,
            DnsPortBusy = dnsPortBusy,
            DnsNote = string.IsNullOrEmpty(dnsNote) ? null : dnsNote,
        };
    }

    public List<LanDevice> GetLanDevices()
    {
        NetInfo info;
        try { info = _gateway.InspectLan(); }
        catch { throw new WinkApiException(400, "请先连接电脑局域网"); }

        var st = _store.Get();
        try { return _gateway.GetDevices(info, st.CustomSwitchIp, st.ConsoleMac); }
        catch { throw new WinkApiException(503, "暂时无法读取设备记录，请手动填写 IP"); }
    }

    public async Task<StatusResponse> UpdateSubscriptionAsync(string? subUrl, CancellationToken ct = default)
    {
        if (_runner.IsRunning)
            throw new WinkApiException(409, "请先停止加速再更新订阅");

        var url = (subUrl ?? "").Trim();
        if (string.IsNullOrEmpty(url))
            url = _store.Get().SubUrl;
        if (string.IsNullOrEmpty(url))
            throw new WinkApiException(400, "请填写订阅地址");

        FetchResult res;
        using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        fetchCts.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            res = await SubParser.FetchAndParseAsync(url, fetchCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new WinkApiException(400, $"订阅更新失败，请检查地址、网络及订阅格式 ({ex.Message})");
        }

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_runner.IsRunning)
                throw new WinkApiException(409, "加速已开启，请停止后更新订阅");

            _store.Update(s =>
            {
                if (s.SubUrl != url)
                {
                    s.Sessions = null;
                    s.Favorites = null;
                }
                s.SubUrl = url;
                s.SubFormat = res.Format;
                s.Nodes = res.Nodes;
                if (!HasTag(res.Nodes, s.DownloadTag))
                {
                    s.DownloadTag = "";
                    s.SplitDownload = false;
                }
                if (s.Favorites is not null)
                    s.Favorites.RemoveAll(t => !HasTag(res.Nodes, t));
                s.LastUpdated = SettingsStore.NowTimestamp();
                if (!HasTag(res.Nodes, s.SelectedTag))
                    s.SelectedTag = PickPreferredNode(res.Nodes);
            });

            lock (_mu) _candidates = [];
        }
        finally
        {
            _ops.Release();
        }

        NotifyStateChanged();
        return GetStatus();
    }

    public async Task StartBoostAsync(CancellationToken ct = default)
    {
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartBoostLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
    }

    private async Task StartBoostLockedAsync(CancellationToken ct)
    {
        if (_closing)
            throw new WinkApiException(400, "WinkVPN 正在退出");
        if (_runner.IsRunning) return;

        if (_activeLan is not null)
            CleanupLocked();
        _gateway.Cleanup();

        var st = _store.Get();
        if (st.Nodes.Count == 0)
            throw new WinkApiException(400, "暂无节点，请先在「设置」中更新订阅");

        NetInfo netInfo;
        try { netInfo = _gateway.InspectLan(); }
        catch (Exception ex) { throw new WinkApiException(400, ex.Message); }

        var (ip, _, resolveErr) = ResolveConsole(netInfo, st);
        if (!string.IsNullOrEmpty(resolveErr))
            throw new WinkApiException(400, resolveErr);

        if (ip != st.CustomSwitchIp)
        {
            _store.Update(next => next.CustomSwitchIp = ip);
            st.CustomSwitchIp = ip;
            _runner.AppendLog("[WinkVPN] 已按绑定的 MAC 更新主机地址");
        }
        if (!string.IsNullOrEmpty(st.CustomSwitchIp))
            netInfo.SuggestedNsIp = st.CustomSwitchIp;

        if (!GatewayHelpers.ValidSwitchIp(netInfo.SuggestedNsIp, netInfo))
            throw new WinkApiException(400, "请在设置中确认主机 IP 与电脑同网段且未被占用");
        if (!HasTag(st.Nodes, st.SelectedTag))
            throw new WinkApiException(400, "请重新选择节点");

        if (st.Mode != WinkModes.DownloadProxy)
        {
            var issues = _conflictMonitor.Check(_gateway, netInfo, _gateway.InspectLink(netInfo, false), false, false, true);
            var blocker = issues.FirstOrDefault(i => i.Level == "block");
            if (blocker is not null)
                throw new WinkApiException(400, $"{blocker.Reason}。{blocker.Advice}");
        }

        CheckListeners(st, netInfo.PcIp);

        var useTun = _gateway.SupportsTun && st.Mode != WinkModes.DownloadProxy;
        var enableDns = useTun;
        var dnsListen = "";
        var dnsPortBusy = false;
        var dnsNote = "";

        if (useTun)
        {
            dnsListen = string.IsNullOrWhiteSpace(netInfo.PcIp) ? "0.0.0.0" : netInfo.PcIp.Trim();
            var dnsErr = _gateway.ProbeDnsBind(dnsListen);
            if (dnsErr is not null)
            {
                enableDns = false;
                dnsPortBusy = true;
                dnsNote = $"电脑的 53 端口不可独占。请将 Switch 首选 DNS 设为 {WinkModes.SwitchFallbackDns}，网关仍填电脑 IP。";
                _runner.AppendLog($"[WinkVPN] 警告: {dnsNote} (详情: {dnsErr.Message})");
            }
        }

        byte[] cfgBytes;
        try
        {
            cfgBytes = GatewayConfigBuilder.BuildGatewayConfig(new GatewayOptions
            {
                ConsoleIp = netInfo.SuggestedNsIp,
                SplitDownload = st.SplitDownload,
                DownloadTag = st.DownloadTag,
                ScenePreset = st.ScenePreset,
                Nodes = st.Nodes,
                SelectedTag = st.SelectedTag,
                Mode = st.Mode,
                ProxyPort = st.ProxyPort,
                ClashApiPort = st.ClashApiPort,
                EnableDns = enableDns,
                DnsListen = dnsListen,
                EnableTun = useTun,
                LanInterface = netInfo.InterfaceName,
                LanIp = netInfo.PcIp,
                LogLevel = "info",
            });
        }
        catch (Exception ex)
        {
            throw new WinkApiException(400, ex.Message);
        }

        if (useTun)
        {
            try { _gateway.PrepareBeforeStart(netInfo.InterfaceIndex, st.HttpPort); }
            catch (Exception ex) { throw new WinkApiException(400, ex.Message); }
        }

        try
        {
            await _runner.StartGatewayAsync(cfgBytes, st.ClashApiPort, netInfo.SuggestedNsIp, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { _gateway.Cleanup(); } catch { }
            throw new WinkApiException(400, ex.Message);
        }

        if (useTun)
        {
            try
            {
                await _gateway.EnableTunForwardingAsync(() => _runner.IsRunning, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var detail = _runner.LastErrorLine();
                try { await _runner.StopAsync().ConfigureAwait(false); } catch { }
                try { _gateway.Cleanup(); } catch { }
                if (ex is CoreExitedException)
                {
                    var msg = !string.IsNullOrEmpty(detail) ? $"sing-box 启动失败: {detail}" : "sing-box 启动后异常退出，请查看运行日志";
                    throw new WinkApiException(400, msg);
                }
                throw new WinkApiException(400, ex.Message);
            }
        }

        lock (_mu)
        {
            _lastNat = null;
            _activeLan = netInfo.Clone();
            _presence.Suppress(DateTimeOffset.UtcNow);
            _idle = new IdleTimer();
            _idleSeconds = 0;
            _downloadWatch = false;
            _automationNote = "";
            _dnsPortBusy = dnsPortBusy;
            _dnsNote = dnsNote;
            _locked = false;
            _failNote = "";
            _failWaiting = false;
            _cooldown = DateTimeOffset.MinValue;
            _sessionLines = new Dictionary<string, SessionLine>(StringComparer.Ordinal);
            BeginHealthLocked(st);
        }

        _onState?.Invoke(true, st.SelectedTag);

        var doneTask = _runner.DoneTask;
        _ = Task.Run(async () =>
        {
            try { await doneTask.ConfigureAwait(false); } catch { }
            await _ops.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_runner.DoneTask == doneTask && _activeLan is not null)
                    CleanupLocked();
            }
            catch (Exception ex)
            {
                _runner.AppendLog($"[WinkVPN] 异常退出后清理网络失败: {ex.Message}");
            }
            finally
            {
                _ops.Release();
            }
            NotifyStateChanged();
        });
    }

    public async Task StopBoostAsync()
    {
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            Exception? stopErr = null;
            try { await _runner.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { stopErr = ex; }

            Exception? cleanErr = null;
            try { CleanupLocked(); }
            catch (Exception ex) { cleanErr = ex; }

            if (stopErr is not null || cleanErr is not null)
                throw new WinkApiException(500, (stopErr ?? cleanErr)!.Message);
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
    }

    public async Task ShutdownAsync()
    {
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            _closing = true;
            Exception? stopErr = null;
            try { await _runner.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { stopErr = ex; }

            Exception? cleanErr = null;
            try { CleanupLocked(); }
            catch (Exception ex) { cleanErr = ex; }

            if (stopErr is not null || cleanErr is not null)
                throw new WinkApiException(500, (stopErr ?? cleanErr)!.Message);
        }
        finally
        {
            _ops.Release();
        }
    }

    public void ToggleBoost()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (_runner.IsRunning) await StopBoostAsync().ConfigureAwait(false);
                else await StartBoostAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _runner.AppendLog($"[WinkVPN] 托盘切换加速失败: {ex.Message}");
            }
        });
    }

    private void CleanupLocked()
    {
        Exception? gwErr = null;
        try { _gateway.Cleanup(); }
        catch (Exception ex) { gwErr = ex; }

        lock (_mu)
        {
            _idle = new IdleTimer();
            _idleSeconds = 0;
            _downloadWatch = false;
            _automationNote = "";
            _lastNat = null;
            _health?.Stop();
            SaveSessionLocked();
            _health?.Dispose();
            _health = null;
            _activeLan = null;
            _dnsPortBusy = false;
            _dnsNote = "";
        }

        _onState?.Invoke(false, "");
        if (gwErr is not null) throw gwErr;
    }

    public async Task<StatusResponse> SelectPathAsync(string tag, bool download = false, CancellationToken ct = default)
    {
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SelectLockedAsync(tag, download, automatic: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    private async Task SelectLockedAsync(string tag, bool download, bool automatic, CancellationToken ct)
    {
        var st = _store.Get();
        if (!HasTag(st.Nodes, tag))
            throw new WinkApiException(400, "节点不存在，请刷新订阅");

        var selector = download ? "download_proxy" : "proxy";
        var old = download ? st.DownloadTag : st.SelectedTag;
        if (download && (!st.SplitDownload || st.ScenePreset == "global" || st.Mode == WinkModes.DownloadProxy || string.IsNullOrEmpty(st.DownloadTag)))
            throw new WinkApiException(400, "请先停止加速并在设置中启用双线路");

        if (old == tag) return;

        var live = _runner.IsRunning;
        if (live)
        {
            using var sCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sCts.CancelAfter(5000);
            try { await _runner.SwitchSelectorAsync(selector, tag, sCts.Token).ConfigureAwait(false); }
            catch (Exception ex) { throw new WinkApiException(400, ex.Message); }
        }

        try
        {
            _store.Update(s =>
            {
                if (download) s.DownloadTag = tag;
                else s.SelectedTag = tag;
            });
        }
        catch (Exception ex)
        {
            if (live)
            {
                try
                {
                    using var rbCts = new CancellationTokenSource(5000);
                    await _runner.SwitchSelectorAsync(selector, old, rbCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    try { await _runner.StopAsync().ConfigureAwait(false); } catch { }
                    try { CleanupLocked(); } catch { }
                    throw new WinkApiException(500, "保存节点和回退均失败，已停止加速");
                }
            }
            throw new WinkApiException(500, ex.Message);
        }

        if (download) return;

        lock (_mu)
        {
            _lastNat = null;
            if (live)
            {
                _locked = !automatic;
                _failNote = "";
                _failWaiting = false;
                CaptureLineLocked();
                BeginHealthLocked(_store.Get());
            }
        }
        if (live) _onState?.Invoke(true, tag);
    }

    public async Task<StatusResponse> UpdateSettingsAsync(SettingsUpdateRequest body, bool isLocal, CancellationToken ct = default)
    {
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (body.Theme is not null && body.Mode is null && !body.HasCustomSwitchIp && !body.HasDownloadTag
                && body.SplitDownload is null && body.ScenePreset is null && body.AutoFailover is null
                && !body.HasGame && body.Favorites is null && string.IsNullOrEmpty(body.ConsoleMac))
            {
                _store.Update(s => s.Theme = body.Theme);
                NotifyStateChanged();
                return GetStatus();
            }

            if (_runner.IsRunning)
                throw new WinkApiException(409, "请先停止加速再修改网关设置");

            if (!string.IsNullOrEmpty(body.Mode) && body.Mode != WinkModes.ConsoleOnly && body.Mode != WinkModes.GlobalRule && body.Mode != WinkModes.DownloadProxy)
                throw new WinkApiException(400, "未知分流模式");

            var st = _store.Get();
            if (body.HasDownloadTag && !string.IsNullOrEmpty(body.DownloadTag) && !HasTag(st.Nodes, body.DownloadTag))
                throw new WinkApiException(400, "下载节点已失效");

            if (body.ScenePreset is not null && !ValidPresets.Contains(body.ScenePreset))
                throw new WinkApiException(400, "未知场景");

            if (body.HasGame && !ValidGames.Contains(body.Game ?? ""))
                throw new WinkApiException(400, "未知游戏档案");

            if (body.Favorites is not null)
            {
                if (body.Favorites.Count > st.Nodes.Count)
                    throw new WinkApiException(400, "收藏过多");
                foreach (var tag in body.Favorites)
                {
                    if (!HasTag(st.Nodes, tag))
                        throw new WinkApiException(400, "请选择已有线路");
                }
            }

            var consoleMac = body.ConsoleMac ?? "";
            if (!string.IsNullOrEmpty(consoleMac) && (!isLocal || !body.HasCustomSwitchIp))
                throw new WinkApiException(403, "请在电脑上确认主机");

            var customIp = body.HasCustomSwitchIp ? (body.CustomSwitchIp ?? "").Trim() : null;
            if (!isLocal && (body.HasCustomSwitchIp || !string.IsNullOrEmpty(body.ConsoleMac)))
                throw new WinkApiException(403, "主机 IP 与设备绑定仅允许在电脑端修改");

            if (customIp is not null)
            {
                NetInfo info;
                try { info = _gateway.InspectLan(); }
                catch { info = new NetInfo(); }

                if (!string.IsNullOrEmpty(consoleMac))
                {
                    var devices = _gateway.GetDevices(info, "", "");
                    if (!devices.Any(d => d.Ip == customIp && string.Equals(d.Mac, consoleMac, StringComparison.OrdinalIgnoreCase)))
                        throw new WinkApiException(409, "设备记录已变化，请刷新后重新确认");
                }
                if (!string.IsNullOrEmpty(customIp) && !GatewayHelpers.ValidSwitchIp(customIp, info))
                    throw new WinkApiException(400, "请填写同一网段中可用的主机 IPv4 地址");
            }

            _store.Update(s =>
            {
                if (body.HasDownloadTag) s.DownloadTag = body.DownloadTag ?? "";
                if (body.SplitDownload.HasValue) s.SplitDownload = body.SplitDownload.Value;
                if (body.ScenePreset is not null) s.ScenePreset = body.ScenePreset;
                if (body.HasGame) s.Game = body.Game ?? "";
                if (body.AutoFailover.HasValue) s.AutoFailover = body.AutoFailover.Value;
                if (body.Favorites is not null) s.Favorites = [.. body.Favorites];
                if (!string.IsNullOrEmpty(body.Mode)) s.Mode = body.Mode;
                if (!string.IsNullOrEmpty(body.Theme)) s.Theme = body.Theme;
                if (!isLocal && (body.HasCustomSwitchIp || !string.IsNullOrEmpty(body.ConsoleMac)))
                throw new WinkApiException(403, "主机 IP 与设备绑定仅允许在电脑端修改");

            if (customIp is not null)
                {
                    if (!string.IsNullOrEmpty(consoleMac) || s.CustomSwitchIp != customIp)
                    {
                        if (s.ConsoleMac != consoleMac)
                        {
                            s.Automation = new AutomationSettings();
                            _presence = new ConsolePresence();
                        }
                        s.ConsoleMac = consoleMac;
                    }
                    s.CustomSwitchIp = customIp;
                }
            });
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    public async Task<int> PreflightAsync(string tag, CancellationToken ct = default)
    {
        if (!_ops.Wait(0))
            throw new WinkApiException(409, "正在处理其他请求，请稍后再测");
        try
        {
            if (_closing || _runner.IsRunning)
                throw new WinkApiException(409, "运行状态已变化，请刷新后重新检测");

            var st = _store.Get();
            var node = st.Nodes.FirstOrDefault(n => n.Tag == st.SelectedTag && n.Tag == tag);
            if (node is null)
                throw new WinkApiException(409, "请先选择线路，再重新检测");

            using var pCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pCts.CancelAfter(8000);
            try
            {
                return await _runner.ProbeNodeAsync(node, pCts.Token).ConfigureAwait(false);
            }
            catch
            {
                throw new WinkApiException(502, "预检未通过，请检查网络或更换线路再测");
            }
        }
        finally
        {
            _ops.Release();
        }
    }

    public async Task<int> TestDelayAsync(string tag, CancellationToken ct = default)
    {
        if (!HasTag(_store.Get().Nodes, tag))
            throw new WinkApiException(400, "节点不存在");

        using var dCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        dCts.CancelAfter(7000);
        try
        {
            return await _runner.TestDelayAsync(tag, dCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new WinkApiException(400, ex.Message);
        }
    }

    public async Task<StatusResponse> TestNatAsync(CancellationToken ct = default)
    {
        if (!_runner.IsRunning)
            throw new WinkApiException(400, "请先开启加速后再测 NAT 类型");

        var st = _store.Get();
        if (st.Mode == WinkModes.DownloadProxy)
            throw new WinkApiException(409, "轻量下载只处理 HTTP 代理请求。检测 UDP 请切到主机网关。");

        var sessionTask = _runner.DoneTask;
        var curNode = st.Nodes.FirstOrDefault(n => n.Tag == st.SelectedTag);

        NatResult nat;
        if (curNode is not null && !curNode.SupportsUdp)
        {
            nat = new NatResult
            {
                NatType = "NAT F",
                Label = "仅支持 TCP",
                SupportsUdp = false,
                Detail = $"当前节点「{curNode.Tag}」为 {curNode.Type.ToUpperInvariant()} 协议，不支持 UDP 转发；请切换到「游戏联机」列表中的 TUIC / Hysteria2 / VLESS 等节点",
            };
        }
        else
        {
            using var nCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            nCts.CancelAfter(7000);
            nat = await StunProber.TestViaSocks5Async("127.0.0.1", st.ProxyPort, null, nCts.Token).ConfigureAwait(false);
            if (!nat.SupportsUdp && !string.IsNullOrEmpty(st.SelectedTag))
            {
                using var dCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dCts.CancelAfter(3000);
                try
                {
                    var delay = await _runner.TestDelayAsync(st.SelectedTag, dCts.Token).ConfigureAwait(false);
                    nat.Label = "未收到 UDP 响应";
                    nat.Detail = $"当前节点 TCP 可通 ({delay}ms)，但上游未开放 UDP 转发或 STUN 无响应，建议更换其他 UDP 节点";
                }
                catch
                {
                    nat.Label = "节点无法连通";
                    nat.Detail = "当前节点 TCP 与 UDP 均超时（节点可能已离线或被阻断），建议先点「批量测速」切换延迟正常的 UDP 节点";
                }
            }
        }

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_runner.DoneTask != sessionTask || !_runner.IsRunning || _store.Get().SelectedTag != st.SelectedTag)
                throw new WinkApiException(409, "线路已变更，请重新检测");
            lock (_mu) _lastNat = nat;
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    public async Task<SmartSelectResult> SmartSelectAsync(string scene, List<string> tags, bool quick = false, CancellationToken ct = default)
    {
        if (tags is null || tags.Count < 1 || tags.Count > 6 || (scene != "game" && scene != "download"))
            throw new WinkApiException(400, "请选择 1 到 6 条候选线路及用途");

        if (!_probeLock.Wait(0))
            throw new WinkApiException(409, "已有推荐任务正在运行");

        try
        {
            var st = _store.Get();
            var game = scene == "game";
            if (game && st.Mode == WinkModes.DownloadProxy)
                throw new WinkApiException(409, "联机测速请切换至主机网关");

            var nodes = new List<ProxyNode>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                if (!seen.Add(tag)) continue;
                var n = st.Nodes.FirstOrDefault(x => x.Tag == tag && (!game || x.SupportsUdp));
                if (n is not null) nodes.Add(n);
            }
            if (nodes.Count == 0)
                throw new WinkApiException(400, "没有符合条件的订阅节点");

            using var evalCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            evalCts.CancelAfter(TimeSpan.FromSeconds(65));
            var live = _runner.Console;

            Task<RouteRating> Probe(ProxyNode n, CancellationToken token)
            {
                var (speed, bonus) = HistoryFor(st, n.Tag, live);
                return _runner.EvaluateAsync(n, game, speed, bonus, token);
            }

            NetInfo info;
            try { info = _gateway.InspectLan(); }
            catch { info = new NetInfo(); }

            var scope = new RouteScope(st.SubUrl, st.LastUpdated, scene, st.Game, st.Mode, st.ScenePreset, info.PcIp, info.RouterGateway, info.Mac);
            List<RouteRating> results;
            var rechecked = false;

            if (quick && await _lastRoute.TryRecheckAsync(DateTimeOffset.UtcNow, scope, nodes, Probe, evalCts.Token).ConfigureAwait(false) is { } reRow)
            {
                results = [reRow];
                rechecked = true;
            }
            else
            {
                results = await ProbeBatchAsync(nodes, Probe, evalCts.Token).ConfigureAwait(false);
            }

            var stable = new List<BackupCandidate>();
            foreach (var row in results)
            {
                if (game && row.Responses == 3 && row.JitterMs < 30 && row.RttMs < 170 && row.Score > 0)
                    stable.Add(new BackupCandidate(row.Tag, row.Score, DateTimeOffset.UtcNow));
            }

            ct.ThrowIfCancellationRequested();
            SortRatings(results, game);

            bool valid;
            await _ops.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var current = _store.Get();
                valid = !_closing && st.LastUpdated == current.LastUpdated && st.SubUrl == current.SubUrl && st.Game == current.Game && st.Mode == current.Mode;
                if (valid && game && !rechecked)
                {
                    lock (_mu) _candidates = stable;
                }
            }
            finally
            {
                _ops.Release();
            }

            if (!valid)
                throw new WinkApiException(409, "配置已改变，请重新测评");

            var best = results.Count > 0 && results[0].Score > 0 ? results[0].Tag : "";
            if (!rechecked)
            {
                _lastRoute = !string.IsNullOrEmpty(best)
                    ? new RouteHint { Scope = scope, At = DateTimeOffset.UtcNow, Best = results[0] }
                    : new RouteHint();
            }

            return new SmartSelectResult { Best = best, Results = results, Rechecked = rechecked };
        }
        finally
        {
            _probeLock.Release();
        }
    }

    public async Task<StatusResponse> QuickStartAsync(string tag, QuickConfig expected, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(expected.Mode))
            throw new WinkApiException(400, "缺少推荐线路或测评前的配置");

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var st = _store.Get();
            if (_closing || _runner.IsRunning || QuickConfigFor(st) != expected)
                throw new WinkApiException(409, "加速状态或配置已变更，请重新选线");

            var valid = st.Nodes.Any(n => n.Tag == tag && (st.Mode == WinkModes.DownloadProxy || n.SupportsUdp));
            if (!valid)
                throw new WinkApiException(409, "推荐线路不适用于当前模式");

            if (st.SelectedTag == tag)
            {
                await StartBoostLockedAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var oldTag = st.SelectedTag;
                _store.Update(next => next.SelectedTag = tag);
                try
                {
                    await StartBoostLockedAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    try { _store.Update(next => next.SelectedTag = oldTag); } catch { }
                    throw;
                }
            }
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    public async Task StopAndSleepAsync(long startedAt, CancellationToken ct = default)
    {
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_closing || _runner.IsRunning != (startedAt > 0) || _runner.StartedAtUnixMs != startedAt)
                throw new WinkApiException(409, "加速会话已变更，请重新确认睡眠");

            try
            {
                await _runner.StopAsync().ConfigureAwait(false);
                CleanupLocked();
            }
            catch (Exception ex)
            {
                throw new WinkApiException(409, $"停止加速或恢复网络失败，已取消睡眠: {ex.Message}");
            }

            try { _gateway.PowerControl("sleep"); }
            catch (Exception ex) { throw new WinkApiException(409, ex.Message); }
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
    }

    public async Task<StatusResponse> ConfigureAutomationAsync(AutomationSettings next, bool isLocal, CancellationToken ct = default)
    {
        if (!isLocal)
            throw new WinkApiException(403, "请在电脑端设置自动化");

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var st = _store.Get();
            if (next.OnConnect && (string.IsNullOrEmpty(st.ConsoleMac) || st.Mode == WinkModes.GlobalRule))
                throw new WinkApiException(400, "请先选择非全局模式并在「查找局域网设备」中绑定主机");

            _store.Update(s => s.Automation = next.Clone());
            if (next.OnConnect != st.Automation.OnConnect)
                _presence = new ConsolePresence();
            _idle = new IdleTimer();
            PublishIdle(0);
            SetAutomationMessage("");
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    public async Task<int> WatchDownloadAsync(long startedAt, bool arm, bool notified, CancellationToken ct = default)
    {
        if (startedAt <= 0)
            throw new WinkApiException(400, "缺少下载会话");

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_closing || _runner.StartedAtUnixMs != startedAt || _store.Get().Mode != WinkModes.DownloadProxy)
                throw new WinkApiException(409, "本次轻量下载已结束");

            if (arm)
            {
                _idle = new IdleTimer { Phone = true };
                SetAutomationMessage("本次下载守候中。低流量不代表下载已完成。");
            }
            else if (!_idle.Phone)
            {
                throw new WinkApiException(409, "下载守候已取消");
            }

            var now = DateTimeOffset.UtcNow;
            _idle.Heartbeat = now;
            if (notified && _idle.Deadline != default)
                _idle.Notified = now;

            var left = _idle.Deadline == default ? 0 : Math.Max(0, (int)Math.Ceiling((_idle.Deadline - now).TotalSeconds));
            PublishIdle(left);
            return left;
        }
        finally
        {
            _ops.Release();
        }
    }

    public async Task<StatusResponse> CancelIdleAsync(long startedAt, CancellationToken ct = default)
    {
        if (startedAt <= 0)
            throw new WinkApiException(400, "缺少加速会话");

        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_runner.StartedAtUnixMs != startedAt)
                throw new WinkApiException(409, "会话已变化");

            _idle = new IdleTimer { Cancelled = true };
            PublishIdle(0);
            SetAutomationMessage("本次加速已取消空闲自动停止。");
        }
        finally
        {
            _ops.Release();
        }
        NotifyStateChanged();
        return GetStatus();
    }

    public async Task WatchConsoleLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) break;
                await AutomationTickAsync(DateTimeOffset.UtcNow).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    internal async Task AutomationTickAsync(DateTimeOffset now)
    {
        if (!_ops.Wait(0)) return;
        try
        {
            if (_closing) return;
            var st = _store.Get();
            if (_runner.IsRunning)
            {
                _presence.Suppress(now);
                if ((st.Automation.StopIdle || _idle.Phone) && st.Mode != WinkModes.GlobalRule)
                    await WatchIdleLockedAsync(now).ConfigureAwait(false);
                return;
            }
            if (!st.Automation.OnConnect || string.IsNullOrEmpty(st.ConsoleMac) || st.Mode == WinkModes.GlobalRule)
                return;

            NetInfo info;
            try { info = _gateway.InspectLan(); }
            catch { return; }

            var (ip, active, err) = ResolveConsole(info, st);
            if (!string.IsNullOrEmpty(err))
            {
                SetAutomationMessage(err);
                return;
            }
            if (!_presence.Arrived(now, ip, active)) return;

            try
            {
                await StartBoostLockedAsync(CancellationToken.None).ConfigureAwait(false);
                SetAutomationMessage("已识别绑定的 Switch，按所选线路启动加速。");
                NotifyStateChanged();
            }
            catch
            {
                SetAutomationMessage("检测到主机，未能自动启动。请检查线路、权限和网关设置。");
            }
        }
        finally
        {
            _ops.Release();
        }
    }

    private async Task WatchIdleLockedAsync(DateTimeOffset now)
    {
        HealthSnapshot? health;
        NetInfo? active;
        lock (_mu)
        {
            health = _health?.Snapshot();
            active = _activeLan?.Clone();
        }

        var stats = _runner.Console;
        var quiet = QuietConsole(now, stats, health) && active is not null && _gateway.InspectLink(active, false).LanReady;
        var sleep = _idle.Phone;

        if (sleep)
        {
            if (now - _idle.Heartbeat > TimeSpan.FromSeconds(25))
            {
                _idle = new IdleTimer { Cancelled = true };
                PublishIdle(0);
                SetAutomationMessage("手机守候已断开，已取消本次自动停止和睡眠。");
                return;
            }
            quiet = quiet && stats!.Bytes >= 10_000_000 && _gateway.SafeToSleep();
            if (!quiet) _idle.Notified = default;
        }

        var (left, due) = _idle.Observe(now, quiet);
        PublishIdle(left);
        if (!due) return;

        if (sleep && !_idle.CanSleep(now))
        {
            _idle = new IdleTimer { Cancelled = true };
            PublishIdle(0);
            SetAutomationMessage("未收到手机倒计时确认，已取消睡眠。");
            return;
        }

        try
        {
            await _runner.StopAsync().ConfigureAwait(false);
            CleanupLocked();
        }
        catch
        {
            SetAutomationMessage("停止后网络清理失败，请检查连接诊断。");
            return;
        }

        SetAutomationMessage("主机已空闲，已自动停止加速。");
        NotifyStateChanged();

        if (sleep && _gateway.SafeToSleep())
        {
            try { _gateway.PowerControl("sleep"); }
            catch { SetAutomationMessage("已停止加速，未能请求睡眠。"); }
        }
    }

    public async Task<DiagnosticsResponse> DiagnoseAsync(bool repair, bool isLocal, CancellationToken ct = default)
    {
        var lockAcquired = false;
        if (repair)
        {
            if (!_ops.Wait(0))
                throw new WinkApiException(409, "当前正在切换网络，请稍后重试");
            lockAcquired = true;
            if (!isLocal || !_runner.IsRunning)
            {
                _ops.Release();
                throw new WinkApiException(403, "请从本机控制台开启加速后修复");
            }
        }

        try
        {
            var s = GetStatus();
            var lite = s.Mode == WinkModes.DownloadProxy;
            var dns = new CheckResult { Level = "warn", Text = "请开启网关后检测本地 DNS。" };
            if (lite)
            {
                dns = new CheckResult { Level = "ok", Text = "轻量下载沿用主机 DNS，无本地 DNS 监听。" };
            }
            else if (s.Running)
            {
                if (s.DnsPortBusy)
                    dns = new CheckResult { Level = "warn", Text = "本机 53 端口被占用。请在主机用备用 DNS 测试连接。" };
                else if (GatewayConfigBuilder.TryParseIPv4(s.Net.PcIp, out var pcIp))
                    dns = await LookupSwitchDnsAsync(pcIp, ct).ConfigureAwait(false);
            }

            var (missing, err) = await _gateway.CheckFirewallAsync(s.HttpPort, s.ProxyPort, lite, s.Running && !s.DnsPortBusy, repair, ct).ConfigureAwait(false);
            var fw = new CheckResult { Level = "ok", Text = "已确认本模式所需的程序和端口规则。仍须验证主机接入。" };
            if (err is not null)
                fw = new CheckResult { Level = "warn", Text = "无法检查或修改防火墙，请在 Windows 中核对程序和专用网络权限。" };
            else if (missing > 0)
                fw = new CheckResult { Level = "warn", Text = $"有 {missing} 条专用网络放行规则未确认。已存在的其他规则仍可能允许连接。" };

            if (repair && err is null && missing == 0)
                _runner.AppendLog("[WinkVPN] 已核对并补充本模式所需的专用网络防火墙规则");

            return new DiagnosticsResponse
            {
                Dns = dns,
                Firewall = fw,
                CanRepair = err is null && missing > 0 && s.Net.IsAdmin && s.Running && !repair,
            };
        }
        finally
        {
            if (lockAcquired) _ops.Release();
        }
    }

    public StatusResponse SetAutoStart(bool enabled)
    {
        try { _gateway.SetAutoStart(enabled); }
        catch (Exception ex) { throw new WinkApiException(400, ex.Message); }
        lock (_autoMu) _autoChecked = DateTimeOffset.MinValue;
        NotifyStateChanged();
        return GetStatus();
    }

    public void ElevateAndRestart()
    {
        if (_gateway.IsAdmin) return;
        try { _gateway.RelaunchAsAdmin("--wait-port"); }
        catch (Exception ex) { throw new WinkApiException(400, ex.Message); }

        _ = Task.Run(async () =>
        {
            await Task.Delay(350).ConfigureAwait(false);
            _onExit?.Invoke();
        });
    }

    public void PowerControl(string action)
    {
        try { _gateway.PowerControl(action); }
        catch (Exception ex) { throw new WinkApiException(400, ex.Message); }
    }

    public RemoteAccessState GetRemoteAccess()
    {
        lock (_mu)
        {
            return new RemoteAccessState
            {
                Pending = _pendingRemoteIp,
                Trusted = [.. (_store.Get().TrustedIps ?? [])],
            };
        }
    }

    public RemoteAccessState UpdateRemoteAccess(string? approve, string? revoke)
    {
        RemoteAccessState result;
        lock (_mu)
        {
            var app = approve ?? "";
            var rev = revoke ?? "";
            if (string.IsNullOrEmpty(rev) && (string.IsNullOrEmpty(app) || app != _pendingRemoteIp))
                throw new WinkApiException(400, "请求已变更，请重新确认地址");

            _store.Update(s =>
            {
                s.TrustedIps ??= [];
                if (!string.IsNullOrEmpty(rev))
                    s.TrustedIps.RemoveAll(ip => ip == rev);
                else if (!s.TrustedIps.Contains(app))
                    s.TrustedIps.Add(app);
            });

            if (string.IsNullOrEmpty(rev))
                _pendingRemoteIp = "";

            result = new RemoteAccessState
            {
                Pending = _pendingRemoteIp,
                Trusted = [.. (_store.GetSnapshot().Settings.TrustedIps ?? [])],
            };
        }
        NotifyStateChanged();
        return result;
    }

    public void SetPendingRemoteIp(string host)
    {
        lock (_mu) _pendingRemoteIp = host;
        NotifyStateChanged();
    }

    public void TriggerExit() => _onExit?.Invoke();

    // --- Health, Failover, Session History, Learning & Helpers ---

    private void BeginHealthLocked(Settings st)
    {
        _health?.Stop();
        _health?.Dispose();

        string? relayHost = null;
        var relayPort = 0;
        var node = st.Nodes.FirstOrDefault(n => n.Tag == st.SelectedTag);
        if (node is not null && node.SupportsUdp && st.Mode != WinkModes.DownloadProxy)
        {
            relayHost = "127.0.0.1";
            relayPort = st.ProxyPort;
        }
        _health = _runner.MonitorLine(st.SelectedTag, relayHost, relayPort, m => _ = TryBackupAsync(m));
    }

    private async Task TryBackupAsync(HealthMonitor monitor)
    {
        if (!_ops.Wait(0)) return;
        try
        {
            var st = _store.Get();
            if (!st.AutoFailover || _closing || !_runner.IsRunning || IsGameLocked(st)) return;

            string tag;
            lock (_mu)
            {
                if (_health != monitor || _locked || DateTimeOffset.UtcNow < _cooldown) return;
                tag = BestBackup(st, _candidates, DateTimeOffset.UtcNow);
                var stats = _runner.Console;
                var msg = "";
                if (stats is null || IsUdpProtected(stats))
                    msg = "联机保护生效或采样未就绪，已保留当前线路。";
                else if (string.IsNullOrEmpty(tag))
                    msg = "缺少近期通过 UDP 检测的同地区备选，请用联机智能推荐检测。";

                if (!string.IsNullOrEmpty(msg))
                {
                    _failNote = msg;
                    _failWaiting = true;
                    return;
                }
                _cooldown = DateTimeOffset.UtcNow.AddMinutes(2);
            }

            string resultMsg;
            try
            {
                await SelectLockedAsync(tag, download: false, automatic: true, CancellationToken.None).ConfigureAwait(false);
                resultMsg = $"连续三次 UDP 探测异常，已从 {st.SelectedTag} 切换至 {tag}。";
            }
            catch
            {
                resultMsg = "自动切线失败，请手动检查线路。";
            }

            lock (_mu)
            {
                _failNote = resultMsg;
                _failWaiting = false;
            }
            _runner.AppendLog("[WinkVPN] " + resultMsg);
            NotifyStateChanged();
        }
        finally
        {
            _ops.Release();
        }
    }

    private void CaptureLineLocked()
    {
        var h = _health?.Snapshot();
        if (h is null || _sessionLines is null) return;
        _sessionLines[h.Tag] = new SessionLine
        {
            Tag = h.Tag,
            Source = h.Source,
            Samples = Math.Min(h.History.Count, 10),
            AvgMs = h.AvgMs,
            JitterMs = h.JitterMs,
            LossRate = h.LossRate,
        };
    }

    private void SaveSessionLocked()
    {
        if (_sessionLines is null) return;
        CaptureLineLocked();
        var st = _store.Get();
        var entry = new SessionRecord
        {
            At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Game = st.Game,
            Mode = st.Mode,
            Main = st.SelectedTag,
            Failed = _runner.Failed,
        };

        var stats = _runner.LastConsole;
        if (stats is not null)
        {
            entry.Bytes = stats.Bytes;
            entry.AverageBps = stats.AverageBps;
            if (stats.Transfers is not null)
            {
                foreach (var (tag, transfer) in stats.Transfers)
                {
                    if (!_sessionLines.TryGetValue(tag, out var line))
                        line = new SessionLine { Tag = tag };
                    line.Tag = tag;
                    line.Bytes = transfer.Bytes;
                    line.Millis = transfer.Millis;
                    line.PeakBps = stats.Peaks.GetValueOrDefault(tag);
                    _sessionLines[tag] = line;
                }
            }
        }

        entry.Lines = _sessionLines.Values.OrderByDescending(l => l.Bytes).ToList();
        _sessionLines = null;

        try
        {
            _store.Update(s =>
            {
                var list = new List<SessionRecord> { entry };
                if (s.Sessions is not null)
                    list.AddRange(s.Sessions.Take(19));
                s.Sessions = list;
            });
        }
        catch
        {
            _runner.AppendLog("[WinkVPN] 未能保存加速记录");
        }
    }

    private void PublishIdle(int seconds)
    {
        lock (_mu)
        {
            _downloadWatch = _idle.Phone;
            _idleSeconds = seconds;
        }
    }

    private void SetAutomationMessage(string text)
    {
        lock (_mu) _automationNote = text;
    }

    private (string Ip, bool Online, string? Error) ResolveConsole(NetInfo info, Settings st)
    {
        if (string.IsNullOrEmpty(st.ConsoleMac))
            return (st.CustomSwitchIp, false, null);
        try
        {
            var devices = _gateway.GetDevices(info, st.CustomSwitchIp, st.ConsoleMac);
            return GatewayHelpers.ResolveConsole(devices, st.CustomSwitchIp, st.ConsoleMac);
        }
        catch (Exception ex)
        {
            return (st.CustomSwitchIp, false, $"无法核对已绑定的主机地址: {ex.Message}");
        }
    }

    private static void CheckListeners(Settings st, string lanIp)
    {
        var proxyHost = st.Mode == WinkModes.DownloadProxy ? lanIp : "127.0.0.1";
        var checks = new (string Name, string Host, int Port)[]
        {
            ("内核控制", "127.0.0.1", st.ClashApiPort),
            ("代理", proxyHost, st.ProxyPort),
        };

        var opened = new List<TcpListener>();
        try
        {
            foreach (var (name, host, port) in checks)
            {
                try
                {
                    var ln = new TcpListener(IPAddress.Parse(host), port);
                    ln.Start();
                    opened.Add(ln);
                }
                catch
                {
                    throw new WinkApiException(400, $"{name}端口 {port} 不可用，请检查端口占用及网卡地址");
                }
            }
        }
        finally
        {
            foreach (var ln in opened)
            {
                try { ln.Stop(); } catch { }
            }
        }
    }

    private static async Task<CheckResult> LookupSwitchDnsAsync(IPAddress dnsServerIp, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(3500);
        try
        {
            // Minimal RFC 1035 A query for ctest.cdn.nintendo.net
            var query = BuildDnsAQuery("ctest.cdn.nintendo.net");
            using var udp = new UdpClient();
            await udp.SendAsync(query, new IPEndPoint(dnsServerIp, 53), cts.Token).ConfigureAwait(false);
            var recv = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
            var ips = ParseDnsARecords(recv.Buffer, query[0], query[1]);
            if (ips.Count == 0)
                return new CheckResult { Level = "warn", Text = "本地 DNS 无有效应答，请核对监听和上游线路，并在主机复测。" };
            if (ips.Any(ip => !GatewayConfigBuilder.IsPrivateIPv4(ip) && !IPAddress.IsLoopback(ip)))
                return new CheckResult { Level = "ok", Text = "本地 DNS 已解析 ctest.cdn.nintendo.net，仍需主机测试转发路径。" };
            return new CheckResult { Level = "warn", Text = "DNS 返回非公网地址，请检查网络。" };
        }
        catch
        {
            return new CheckResult { Level = "warn", Text = "本地 DNS 无有效应答，请核对监听和上游线路，并在主机复测。" };
        }
    }

    private static byte[] BuildDnsAQuery(string domain)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x57, 0x4B, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        foreach (var label in domain.Split('.'))
        {
            ms.WriteByte((byte)label.Length);
            foreach (var ch in label) ms.WriteByte((byte)ch);
        }
        ms.Write(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 }); // QTYPE=A, QCLASS=IN
        return ms.ToArray();
    }

    private static List<IPAddress> ParseDnsARecords(byte[] resp, byte idHi, byte idLo)
    {
        var ips = new List<IPAddress>();
        if (resp.Length < 12 || resp[0] != idHi || resp[1] != idLo) return ips;
        var qdCount = (resp[4] << 8) | resp[5];
        var anCount = (resp[6] << 8) | resp[7];
        var pos = 12;

        static int SkipName(byte[] buf, int idx)
        {
            while (idx < buf.Length)
            {
                var len = buf[idx];
                if (len == 0) return idx + 1;
                if ((len & 0xC0) == 0xC0) return idx + 2;
                idx += 1 + len;
            }
            return buf.Length;
        }

        for (var q = 0; q < qdCount && pos < resp.Length; q++)
        {
            pos = SkipName(resp, pos) + 4;
        }
        for (var a = 0; a < anCount && pos + 10 <= resp.Length; a++)
        {
            pos = SkipName(resp, pos);
            if (pos + 10 > resp.Length) break;
            var rtype = (resp[pos] << 8) | resp[pos + 1];
            var rdLen = (resp[pos + 8] << 8) | resp[pos + 9];
            pos += 10;
            if (pos + rdLen > resp.Length) break;
            if (rtype == 1 && rdLen == 4)
                ips.Add(new IPAddress(resp.AsSpan(pos, 4)));
            pos += rdLen;
        }
        return ips;
    }

    public static bool HasTag(IEnumerable<ProxyNode> nodes, string tag) =>
        !string.IsNullOrEmpty(tag) && nodes.Any(n => n.Tag == tag);

    public static string PickPreferredNode(List<ProxyNode> nodes)
    {
        foreach (var region in new[] { "日本", "香港", "新加坡", "台湾", "韩国" })
        {
            var match = nodes.FirstOrDefault(n => n.SupportsUdp && n.Region == region);
            if (match is not null) return match.Tag;
        }
        var udp = nodes.FirstOrDefault(n => n.SupportsUdp);
        if (udp is not null) return udp.Tag;
        var near = nodes.FirstOrDefault(n => n.Region is "日本" or "香港");
        if (near is not null) return near.Tag;
        return nodes.FirstOrDefault()?.Tag ?? "";
    }

    public static QuickConfig QuickConfigFor(Settings s) => new()
    {
        Mode = s.Mode,
        Selected = s.SelectedTag,
        LastUpdated = s.LastUpdated,
        Game = s.Game,
        Preset = s.ScenePreset,
        Console = s.CustomSwitchIp,
        Split = s.SplitDownload,
        Download = s.DownloadTag,
    };

    public static bool IsGameLocked(Settings st) =>
        st.Game is "hunter" or "kart" or "dance" or "play" || st.ScenePreset == "p2p_strict";

    public static bool IsUdpProtected(ConsoleStats? stats) =>
        stats is not null && (stats.MatchPinned || stats.Udp > 0 || (stats.LastUdp > 0 && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(stats.LastUdp) < TimeSpan.FromMinutes(1)));

    public static Dictionary<string, string> LearnedRoutes(Settings st)
    {
        var game = new Dictionary<string, (double Sum, double Weight)>(StringComparer.Ordinal);
        var download = new Dictionary<string, (double Sum, double Weight)>(StringComparer.Ordinal);

        static void Add(Dictionary<string, (double Sum, double Weight)> dst, string tag, double score, double weight)
        {
            var cur = dst.GetValueOrDefault(tag);
            dst[tag] = (cur.Sum + score * weight, cur.Weight + weight);
        }

        var sessions = st.Sessions ?? [];
        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            if (s.Failed) continue;
            var recency = 1.0 / (1 + i);
            foreach (var l in s.Lines)
            {
                if (l.Millis >= 5000 && l.Bytes >= 1_000_000)
                    Add(download, l.Tag, 1000.0 * l.Bytes / l.Millis, recency * Math.Min(1.0, l.Millis / 30000.0));
                if (s.Game == st.Game && l.Source == "stun" && l.Samples >= 3 && (l.AvgMs > 0 || l.LossRate >= 50))
                {
                    var quality = Math.Max(0.0, 400.0 - l.AvgMs - 2.0 * l.JitterMs - 10.0 * l.LossRate);
                    Add(game, l.Tag, quality, recency * Math.Min(10, l.Samples));
                }
            }
        }

        var picks = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (scene, table) in new[] { ("game", game), ("download", download) })
        {
            var best = 0.0;
            foreach (var n in st.Nodes)
            {
                if (scene == "game" && !n.SupportsUdp) continue;
                if (table.TryGetValue(n.Tag, out var e) && e.Weight > 0 && e.Sum / e.Weight > best)
                {
                    best = e.Sum / e.Weight;
                    picks[scene] = n.Tag;
                }
            }
        }
        return picks;
    }

    public static (long SpeedBps, int Bonus) HistoryFor(Settings st, string tag, ConsoleStats? live)
    {
        double total = 0, elapsed = 0;
        var bonus = st.Favorites?.Contains(tag) == true ? 1 : 0;

        void Add(long bytes, long ms, int age)
        {
            if (ms >= 5000 && bytes >= 1_000_000)
            {
                var weight = Math.Min(ms, 30_000) / (double)(1 + age);
                total += (double)bytes / ms * weight;
                elapsed += weight;
            }
        }

        if (live?.Transfers is not null && live.Transfers.TryGetValue(tag, out var lt))
            Add(lt.Bytes, lt.Millis, 0);

        var sessions = st.Sessions ?? [];
        for (var age = 0; age < sessions.Count; age++)
        {
            var s = sessions[age];
            if (s.Failed) continue;
            foreach (var l in s.Lines)
            {
                if (l.Tag != tag) continue;
                Add(l.Bytes, l.Millis, age);
                if (s.Game == st.Game && l.Source == "stun" && l.Samples >= 3 && l.LossRate < 10 && l.JitterMs < 30 && l.AvgMs > 0)
                    bonus = 4;
            }
        }

        return elapsed == 0 ? (0, bonus) : ((long)(total * 1000.0 / elapsed), bonus);
    }

    public static void SortRatings(List<RouteRating> rows, bool game)
    {
        rows.Sort((a, b) =>
        {
            if (!game && a.SpeedBps != b.SpeedBps) return b.SpeedBps.CompareTo(a.SpeedBps);
            if (a.Score != b.Score) return b.Score.CompareTo(a.Score);
            return game ? a.RttMs.CompareTo(b.RttMs) : a.HttpMs.CompareTo(b.HttpMs);
        });
    }

    private static async Task<List<RouteRating>> ProbeBatchAsync(
        List<ProxyNode> nodes,
        Func<ProxyNode, CancellationToken, Task<RouteRating>> probe,
        CancellationToken ct)
    {
        var results = new RouteRating?[nodes.Count];
        using var gate = new SemaphoreSlim(Math.Min(3, nodes.Count));
        var tasks = new Task[nodes.Count];

        for (var i = 0; i < nodes.Count; i++)
        {
            var idx = i;
            tasks[idx] = Task.Run(async () =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested) return;
                    using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    itemCts.CancelAfter(9000);
                    results[idx] = await probe(nodes[idx], itemCts.Token).ConfigureAwait(false);
                }
                catch { }
                finally
                {
                    gate.Release();
                }
            }, ct);
        }

        try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
        return results.Where(r => r is not null && !string.IsNullOrEmpty(r.Tag)).Cast<RouteRating>().ToList();
    }

    public static string BestBackup(Settings st, List<BackupCandidate> candidates, DateTimeOffset now)
    {
        var region = st.Nodes.FirstOrDefault(n => n.Tag == st.SelectedTag)?.Region ?? "";
        if (string.IsNullOrEmpty(region) || region == "其他") return "";

        BackupCandidate? best = null;
        foreach (var c in candidates)
        {
            if (c.Tag == st.SelectedTag || (best is not null && c.Score <= best.Score)
                || now - c.At > TimeSpan.FromMinutes(10) || c.At > now)
                continue;
            if (st.Nodes.Any(n => n.Tag == c.Tag && n.Region == region && n.SupportsUdp))
                best = c;
        }
        return best?.Tag ?? "";
    }

    public static bool QuietConsole(DateTimeOffset now, ConsoleStats? s, HealthSnapshot? h)
    {
        var healthOk = h is not null && (h.State == "good" || (h.Source == "http" && h.State == "warn"));
        if (s is null || !s.Seen || s.History.Count == 0 || s.Active != 0 || s.LastUdp > 0 || s.MatchPinned
            || !healthOk || h!.History.Count == 0)
            return false;

        var healthAge = now - DateTimeOffset.FromUnixTimeMilliseconds(h.History[^1].At);
        if (healthAge < TimeSpan.FromSeconds(-1) || healthAge > TimeSpan.FromSeconds(30))
            return false;

        var last = DateTimeOffset.FromUnixTimeMilliseconds(s.History[^1].At);
        if (now - last > TimeSpan.FromSeconds(3) || last - now > TimeSpan.FromSeconds(1))
            return false;

        for (var idx = s.History.Count - 1; idx >= 0; idx--)
        {
            var sample = s.History[idx];
            if (now - DateTimeOffset.FromUnixTimeMilliseconds(sample.At) > TimeSpan.FromSeconds(12))
                break;
            if (sample.Down + sample.Up >= 10 * 1024 || (idx > 0 && sample.At - s.History[idx - 1].At > 3000))
                return false;
        }
        return true;
    }

    public sealed record BackupCandidate(string Tag, int Score, DateTimeOffset At);

    private sealed record RouteScope(string Source, string Updated, string Scene, string Game, string Mode, string Preset, string Local, string Router, string Nic);

    private sealed class RouteHint
    {
        public RouteScope? Scope { get; set; }
        public DateTimeOffset At { get; set; }
        public RouteRating? Best { get; set; }

        public async Task<RouteRating?> TryRecheckAsync(
            DateTimeOffset now,
            RouteScope scope,
            List<ProxyNode> nodes,
            Func<ProxyNode, CancellationToken, Task<RouteRating>> probe,
            CancellationToken ct)
        {
            if (Scope != scope || string.IsNullOrEmpty(scope.Local) || now < At || now - At >= TimeSpan.FromMinutes(5) || Best is null || Best.Score == 0)
                return null;

            var node = nodes.FirstOrDefault(n => n.Tag == Best.Tag);
            if (node is null) return null;

            using var testCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            testCts.CancelAfter(6000);
            try
            {
                var row = await probe(node, testCts.Token).ConfigureAwait(false);
                var ok = row.Score > 0 && !testCts.IsCancellationRequested;
                if (scope.Scene == "game")
                    ok = ok && row.Responses == 3 && row.JitterMs < 30 && row.RttMs < 170 && row.Score + 8 >= Best.Score;
                else
                    ok = ok && row.HttpMs > 0 && row.HttpMs <= Math.Max(150, Best.HttpMs * 2);
                return ok ? row : null;
            }
            catch
            {
                return null;
            }
        }
    }

    private sealed class ConsolePresence
    {
        private DateTimeOffset _lastSeen;
        private string _ip = "";
        private bool _suppressed;

        public void Suppress(DateTimeOffset now)
        {
            _lastSeen = now;
            _suppressed = true;
            _ip = "";
        }

        public bool Arrived(DateTimeOffset now, string ip, bool active)
        {
            if (!active)
            {
                _ip = "";
                if (now - _lastSeen >= TimeSpan.FromMinutes(10))
                    _suppressed = false;
                return false;
            }

            var ready = !_suppressed && !string.IsNullOrEmpty(ip) && ip == _ip && now - _lastSeen <= TimeSpan.FromSeconds(12);
            _lastSeen = now;
            _ip = ip;
            if (ready) Suppress(now);
            return ready;
        }
    }

    private sealed class IdleTimer
    {
        public bool Phone { get; set; }
        public DateTimeOffset Heartbeat { get; set; }
        public DateTimeOffset Notified { get; set; }
        public DateTimeOffset Quiet { get; set; }
        public DateTimeOffset Last { get; set; }
        public DateTimeOffset Deadline { get; set; }
        public bool Cancelled { get; set; }

        public (int Remaining, bool Due) Observe(DateTimeOffset now, bool quiet)
        {
            if (Cancelled) return (0, false);
            if (!quiet || now < Last || now - Last > TimeSpan.FromSeconds(12))
            {
                Quiet = default;
                Deadline = default;
            }
            Last = now;
            if (!quiet) return (0, false);
            if (Quiet == default) Quiet = now;
            if (now - Quiet < TimeSpan.FromMinutes(10)) return (0, false);
            if (Deadline == default) Deadline = now.AddMinutes(1);
            var rem = Math.Max(0, (int)Math.Ceiling((Deadline - now).TotalSeconds));
            return (rem, now >= Deadline);
        }

        public bool CanSleep(DateTimeOffset now) =>
            Phone && !Cancelled && Deadline != default && now >= Deadline
            && Notified >= Deadline.AddMinutes(-1) && now - Notified <= TimeSpan.FromSeconds(15)
            && Heartbeat <= now.AddSeconds(1) && now - Heartbeat <= TimeSpan.FromSeconds(15);
    }
}

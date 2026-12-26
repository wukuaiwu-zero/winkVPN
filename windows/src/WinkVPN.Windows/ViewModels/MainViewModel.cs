using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using WinkVPN.Core.Models;
using WinkVPN.Core.Server;

namespace WinkVPN.Windows.ViewModels;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        return true;
    }

    protected void Raise([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public sealed class KeyValueRow(string key, string value, bool copyable = false)
{
    public string Key { get; } = key;
    public string Value { get; } = value;
    public bool Copyable { get; } = copyable;
}

public sealed class NodeMeasurement
{
    public bool Pending { get; set; }
    public int? DelayMs { get; set; }
    public int? SpreadMs { get; set; }
    public int Count { get; set; }
    public int Total { get; set; }
}

public sealed class NodeRowViewModel : ViewModelBase
{
    public string Tag { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string RegionCode { get; init; } = "•";
    public string Region { get; init; } = "其他";
    public string Protocol { get; init; } = "";
    public bool SupportsUdp { get; init; }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _isFavorite;
    public bool IsFavorite { get => _isFavorite; set => Set(ref _isFavorite, value); }

    private string _metaText = "";
    public string MetaText { get => _metaText; set => Set(ref _metaText, value); }

    private string _metricText = "—";
    public string MetricText { get => _metricText; set => Set(ref _metricText, value); }

    private string _delayText = "测延迟";
    public string DelayText { get => _delayText; set => Set(ref _delayText, value); }

    private string _delayState = "idle"; // idle | pending | ok | error
    public string DelayState { get => _delayState; set => Set(ref _delayState, value); }

    private string _usageText = "";
    public string UsageText { get => _usageText; set => Set(ref _usageText, value); }

    private string _actionText = "选择";
    public string ActionText { get => _actionText; set => Set(ref _actionText, value); }
}

public sealed class MainViewModel : ViewModelBase
{
    private static readonly Dictionary<string, string> RegionCodes = new()
    {
        ["日本"] = "JP", ["香港"] = "HK", ["新加坡"] = "SG", ["台湾"] = "TW",
        ["韩国"] = "KR", ["美国"] = "US", ["欧洲"] = "EU", ["东南亚"] = "SEA",
    };

    private static readonly string[] RegionPriority = ["日本", "香港", "新加坡", "台湾", "韩国"];

    public static readonly Dictionary<string, (string Label, string DefaultPreset, string Tip)> GamePresets = new()
    {
        [""] = ("通用", "balanced", "均衡策略，适合日常 eShop 与联机。"),
        ["eshop"] = ("eShop 下载", "eshop_fast", "先登录商店，再试下载。推荐优先比较实际持续速度。"),
        ["update"] = ("游戏更新", "eshop_fast", "从游戏菜单检查更新，观察下载线路连接数。"),
        ["hunter"] = ("怪猎", "p2p_strict", "先测试连接，再验证进房和完成任务。联机期间锁定线路。"),
        ["dance"] = ("舞力全开", "balanced", "分别验证育碧登录、歌曲播放和多人房间。联机期间锁定线路。"),
        ["kart"] = ("马力欧卡丁车", "p2p_strict", "请在主机测试 NAT，再尝试加入房间。联机期间锁定线路。"),
        ["play"] = ("游戏联机", "balanced", "测试连接后再验证进房。联机期间锁定线路。"),
    };

    public static readonly Dictionary<string, string> PresetLabels = new()
    {
        ["balanced"] = "均衡",
        ["eshop_fast"] = "下载优先",
        ["p2p_strict"] = "严格联机",
        ["global"] = "全部走主线路",
    };

    private readonly WinkController _controller;
    private readonly Dictionary<string, NodeMeasurement> _measurements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object?> _propCache = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _searchTimer;
    private CancellationTokenSource? _batchCts;
    private long _batchGen;
    private int _batchDone;
    private int _batchTotal;
    private DateTimeOffset _quietSince;
    private bool _quietAlertShown;
    private bool _dismissedRecoveryNote;
    private string _lastSubSig = "";
    private (int Count, long LastAt, long LastDown, long LastUp) _lastThroughputSig;
    private (int Count, long LastAt, long LastRtt) _lastPulseSig;

    public WinkController Controller => _controller;

    private StatusResponse _status;
    public StatusResponse Status => _status;

    public string AppVersion { get; } = typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "3.2.6";

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        private set
        {
            if (Set(ref _busy, value))
            {
                RaiseIfChanged(nameof(CanToggleBoost), CanToggleBoost);
                RaiseIfChanged(nameof(CanSwitchMode), CanSwitchMode);
                RaiseIfChanged(nameof(CanChangeDownloadTag), CanChangeDownloadTag);
                RaiseIfChanged(nameof(BoostButtonText), BoostButtonText);
            }
        }
    }

    private string _scene = "download"; // download | game
    public string Scene
    {
        get => _scene;
        set
        {
            if (Set(ref _scene, value))
            {
                CancelBatch();
                Expanded = false;
                SortBy = "default";
                SortReversed = false;
                SearchText = "";
                RefreshView();
            }
        }
    }

    private bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value)) { if (!value) SearchText = ""; RefreshNodes(); } }
    }

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value))
            {
                if (string.IsNullOrEmpty(value))
                {
                    _searchTimer.Stop();
                    RefreshNodes();
                }
                else
                {
                    _searchTimer.Stop();
                    _searchTimer.Start();
                }
            }
        }
    }

    private string _sortBy = "default"; // default | quality | delay
    public string SortBy { get => _sortBy; private set => Set(ref _sortBy, value); }
    public bool SortReversed { get; private set; }

    private string _toastText = "";
    public string ToastText { get => _toastText; private set { if (Set(ref _toastText, value)) Raise(nameof(HasToast)); } }
    public bool HasToast => !string.IsNullOrEmpty(_toastText);

    // Header & Banners
    public string HostBadge => string.IsNullOrEmpty(_status.Net.PcIp) ? "未连局域网" : _status.Net.PcIp;
    public string AdminBadge => _status.Net.IsAdmin ? "管理员" : "普通权限";
    public bool ShowAdminElevateButton => !_status.Net.IsAdmin && _status.Mode != WinkModes.DownloadProxy;

    public bool HasNotice => !string.IsNullOrEmpty(NoticeText);
    public string NoticeText
    {
        get
        {
            var block = _status.Conflicts?.FirstOrDefault(c => c.Level == "block");
            if (block is not null)
                return string.IsNullOrEmpty(block.Advice) ? block.Reason : $"{block.Reason}：{block.Advice}";
            if (_status.CoreFailed)
                return "上次内核异常退出，请查看运行日志或连接诊断。";
            if (!_dismissedRecoveryNote && !string.IsNullOrEmpty(_status.RecoveryNote))
                return _status.RecoveryNote;
            if (!string.IsNullOrEmpty(_status.FailoverNote)) return _status.FailoverNote;
            if (!string.IsNullOrEmpty(_status.AutomationNote)) return _status.AutomationNote;
            var warn = _status.Conflicts?.FirstOrDefault();
            if (warn is null) return "";
            return string.IsNullOrEmpty(warn.Advice) ? warn.Reason : $"{warn.Reason}（{warn.Advice}）";
        }
    }
    public bool NoticeIsBlocking => _status.Conflicts?.Any(c => c.Level == "block") == true || _status.CoreFailed;

    public bool HasIdleCountdown => _status.IdleSeconds > 0 || _status.DownloadWatch;
    public string IdleCountdownText => _status.IdleSeconds > 0
        ? $"主机空闲，{_status.IdleSeconds} 秒后停止加速{(_status.DownloadWatch ? "并睡眠" : "")}"
        : "手机下载守候中 · 电脑正在检测主机流量";

    // Hero
    public bool IsBoosting => _status.Running;
    public bool IsGatewayMode => _status.Mode != WinkModes.DownloadProxy;
    public bool IsDownloadMode => _status.Mode == WinkModes.DownloadProxy;
    public string GatewayModeLabel => _status.Mode == WinkModes.GlobalRule ? "主机网关 · 全局" : "主机网关";
    public bool CanToggleBoost => !Busy;
    public bool CanSwitchMode => !Busy && !_status.Running;
    public bool CanChangeDownloadTag => !Busy;

    public string Headline
    {
        get
        {
            if (!_status.HasSubscription || _status.Nodes.Count == 0) return "先导入订阅开始加速";
            if (_status.Running)
                return IsDownloadMode ? "轻量下载代理运行中" : "Switch 网关加速运行中";
            return IsDownloadMode ? "准备就绪 · 轻量 HTTP 下载" : "准备就绪 · Switch 主机网关";
        }
    }

    public string Subtitle
    {
        get
        {
            if (_status.Nodes.Count == 0) return "支持 Clash / Mihomo YAML 与 sing-box JSON 订阅，在「设置」粘贴链接即可导入。";
            var cur = SelectedNode;
            if (cur is null) return "请先在下方选择一条可用线路。";
            var split = IsSplitActive ? $" · 下载分流 { _status.DownloadTag }" : "";
            return $"当前线路：{cur.Tag} ({cur.Region} · {cur.Type.ToUpperInvariant()}){split}";
        }
    }

    public string BoostButtonText => Busy ? "处理中…" : (_status.Running ? "停止加速" : "开启加速");

    public string ElapsedText
    {
        get
        {
            if (!_status.Running || _status.StartedAt <= 0) return "";
            var elapsed = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(_status.StartedAt);
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            return elapsed.TotalHours >= 1
                ? $"已运行 {(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m"
                : $"已运行 {elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }
    }

    // Setup / Live Card
    public bool ShowLiveConsoleSummary => _status.Running && _status.Console?.Seen == true;
    public string SetupCardTitle => ShowLiveConsoleSummary ? "主机实况" : "Switch 配网";
    public ObservableCollection<KeyValueRow> SetupRows { get; } = [];
    public string NextStepHint { get; private set; } = "";

    // Telemetry KPI Cards
    public string ServiceLabel => IsDownloadMode ? "下载代理" : "电脑网关";
    public string PcStateText => _status.Running ? "运行中" : (_status.Link.LanReady ? "就绪" : "无局域网");
    public string ConsoleStateText
    {
        get
        {
            if (!_status.Running) return _status.ConsoleBound ? "已绑定 MAC" : "等待开启";
            var c = _status.Console;
            if (c is null || !c.Seen) return "等待主机接入";
            if (c.Udp > 0) return $"已接入 · UDP {c.Udp}";
            return c.Active > 0 ? $"已接入 · {c.Active} 连接" : "已接入 · 待机";
        }
    }

    public string NodeStateText
    {
        get
        {
            var tag = _status.SelectedTag;
            if (!string.IsNullOrEmpty(tag) && _measurements.TryGetValue(tag, out var m))
            {
                if (m.Pending) return "检测中…";
                if (m.DelayMs.HasValue) return $"HTTP {m.DelayMs} ms";
                return "检测超时";
            }
            if (_status.Health is { RttMs: > 0 } h) return $"{h.Source.ToUpperInvariant()} {h.RttMs} ms";
            if (_status.Nat is { } nat) return nat.SupportsUdp ? $"{nat.NatType} · {nat.RttMs}ms" : "仅 TCP";
            return _status.Running ? "点击测速" : "点击预检";
        }
    }

    public string DownRateText => FormatRate(_status.Console?.DownBps ?? 0);
    public string UpRateText => FormatRate(_status.Console?.UpBps ?? 0);
    public IReadOnlyList<TrafficSample> ThroughputHistory => _status.Console?.History ?? [];

    // Pulse Strip
    public bool ShowPulseStrip => _status.Running && _status.Health is not null;
    public string ProbeKindText => _status.Health?.Source == "stun" ? "UDP · STUN" : "HTTP 探测";
    public string PulseRttText => _status.Health is { RttMs: > 0 } h ? $"{h.RttMs} ms" : "—";
    public string PulseAvgText => _status.Health is { AvgMs: > 0 } h ? $"{h.AvgMs} ms" : "—";
    public string PulseJitterText => _status.Health is { } h && h.History.TakeLast(10).Count(p => p.Ok) >= 2 ? $"{h.JitterMs} ms" : "—";
    public string PulseLossText => _status.Health is { History.Count: > 0 } h ? $"{h.LossRate:0.#}%" : "—";
    public string PulseLockNote
    {
        get
        {
            var h = _status.Health;
            if (h is null) return "";
            if (h.Source != "stun") return "仅测 HTTP";
            if (_status.LineLocked || (_status.Console?.Udp ?? 0) > 0) return "联机保护 · 已锁线";
            return _status.AutoFailover ? "自动备选已开" : "手动切线";
        }
    }
    public IReadOnlyList<HealthPoint> PulsePoints => _status.Health?.History ?? [];

    // Strategy Bar
    public bool IsSplitActive => !IsDownloadMode && _status.SplitDownload && !string.IsNullOrEmpty(_status.DownloadTag) && _status.ScenePreset != "global";
    public string StrategyButtonText
    {
        get
        {
            if (IsDownloadMode) return "HTTP 下载  ›";
            var gameLabel = GamePresets.TryGetValue(_status.Game ?? "", out var g) ? g.Label : "通用";
            var presetLabel = PresetLabels.TryGetValue(string.IsNullOrEmpty(_status.ScenePreset) ? "balanced" : _status.ScenePreset, out var p) ? p : "均衡";
            return $"{gameLabel} · {presetLabel}  ›";
        }
    }

    public bool IsCurrentFavorite => !string.IsNullOrEmpty(_status.SelectedTag) && (_status.Favorites?.Contains(_status.SelectedTag) ?? false);
    public string FavoriteButtonText => IsCurrentFavorite ? "★ 已收藏" : "☆ 收藏线路";
    public bool ShowFavoriteButton => !_status.Running && SelectedNode is not null;
    public string SmartButtonText => Scene == "game" ? "联机智能推荐" : "下载智能推荐";
    public bool HasNodes => _status.Nodes.Count > 0;
    public bool HasSessions => _status.Sessions?.Count > 0;
    public bool ShowEditAddressButton => !_status.Running;
    public bool IsDownloadScene => Scene == "download";
    public bool IsGameScene => Scene == "game";
    public bool HasVisibleNodes => VisibleNodes.Count > 0;
    public bool ShowEmptyNodes => VisibleNodes.Count == 0;
    public ObservableCollection<string> AllNodeTags { get; } = [];
    public string SelectedDownloadTag => _status.DownloadTag ?? "";

    // Node List
    public ObservableCollection<NodeRowViewModel> VisibleNodes { get; } = [];
    public string NodeListTitle => Expanded ? (Scene == "game" ? "联机线路" : "全部线路") : "常用线路";
    public string NodeCountText => $"{VisibleNodes.Count} 条";
    public string ExpandButtonText => Expanded ? "收起" : "更多线路";
    public bool ShowExpandButton => Expanded || VisibleNodes.Count < SceneNodes().Count;
    public string MetaColumnHeader => Expanded ? "协议" : "地区";
    public string QualityColumnHeader => (Scene == "game" ? "HTTP 波动" : "本次峰值") + SortArrow("quality");
    public string DelayColumnHeader => "HTTP 延迟" + SortArrow("delay");
    public bool IsBatchRunning => _batchCts is not null;
    public string BatchButtonText => IsBatchRunning ? $"取消 {_batchDone}/{_batchTotal}" : "批量测 HTTP";
    public bool ShowBatchButton => _status.Running;
    public string EmptyNodesText => _status.Nodes.Count == 0
        ? "尚未导入订阅，请点击右上角「设置」导入 Clash 或 sing-box 订阅链接。"
        : !string.IsNullOrWhiteSpace(SearchText)
            ? "没有匹配搜索条件的线路。"
            : "当前订阅中没有支持 UDP 的联机候选线路。";
    public string FooterHintText => IsSplitActive
        ? "列表切换主线路；若仅更换下载线路，请使用上方「下载线路」下拉框。"
        : IsDownloadMode
            ? "轻量下载仅加速 Switch HTTP 代理下载；联机请切换到主机网关。"
            : _status.Running
                ? (Scene == "game" ? "联机测速每条测 3 次取中位数，波动为极差。" : "峰值按本次主机持续连接采样，HTTP 延迟不代表下载带宽。")
                : "未开启时点「线路检测」可启动独立临时内核预检当前线路。";

    public ProxyNode? SelectedNode => _status.Nodes.FirstOrDefault(n => n.Tag == _status.SelectedTag);

    public MainViewModel(WinkController controller, StatusResponse? initialStatus = null)
    {
        _controller = controller;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3500) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastText = "";
        };
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RefreshNodes();
        };

        _status = initialStatus ?? controller.GetStatus();
        _lastSubSig = $"{_status.SubFormat}|{_status.LastUpdated}|{_status.Nodes.Count}";
        RefreshView();
    }

    public void ShowToast(string message)
    {
        void Apply()
        {
            ToastText = message;
            _toastTimer.Stop();
            if (!string.IsNullOrEmpty(message))
                _toastTimer.Start();
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.InvokeAsync(Apply);
        else
            Apply();
    }

    public void RefreshStatus() => ApplyStatus(_controller.GetStatus());

    public async Task RefreshStatusAsync()
    {
        var next = await Task.Run(() => _controller.GetStatus()).ConfigureAwait(true);
        ApplyStatus(next);
    }

    public void ApplyStatus(StatusResponse next)
    {
        _status = next;
        if (next.Running && !string.IsNullOrEmpty(next.RecoveryNote))
            _dismissedRecoveryNote = true;

        var subSig = $"{next.SubFormat}|{next.LastUpdated}|{next.Nodes.Count}";
        if (subSig != _lastSubSig)
        {
            _lastSubSig = subSig;
            _measurements.Clear();
        }

        CheckQuietDownloadAlert();
        RefreshView();
    }

    private void CheckQuietDownloadAlert()
    {
        var c = _status.Console;
        if (!_status.Running || c is null || c.Bytes < 10_000_000 || c.DownBps > 10_000)
        {
            _quietSince = default;
            _quietAlertShown = false;
        }
        else if (Scene == "download")
        {
            if (_quietSince == default) _quietSince = DateTimeOffset.UtcNow;
            if (!_quietAlertShown && DateTimeOffset.UtcNow - _quietSince > TimeSpan.FromMinutes(1))
            {
                _quietAlertShown = true;
                ShowToast("下载流量已低于 10 KB/s 一分钟，请检查 Switch 进度。");
            }
        }
    }

    private void RaiseIfChanged<T>(string propName, T currentValue)
    {
        if (_propCache.TryGetValue(propName, out var prev) && EqualityComparer<T>.Default.Equals((T?)prev, currentValue))
            return;
        _propCache[propName] = currentValue;
        Raise(propName);
    }

    private void RefreshView()
    {
        RebuildSetupRows();
        RefreshAllNodeTags();
        RefreshNodes();

        RaiseIfChanged(nameof(HostBadge), HostBadge);
        RaiseIfChanged(nameof(AdminBadge), AdminBadge);
        RaiseIfChanged(nameof(ShowAdminElevateButton), ShowAdminElevateButton);
        RaiseIfChanged(nameof(HasNotice), HasNotice);
        RaiseIfChanged(nameof(NoticeText), NoticeText);
        RaiseIfChanged(nameof(NoticeIsBlocking), NoticeIsBlocking);
        RaiseIfChanged(nameof(HasIdleCountdown), HasIdleCountdown);
        RaiseIfChanged(nameof(IdleCountdownText), IdleCountdownText);
        RaiseIfChanged(nameof(IsBoosting), IsBoosting);
        RaiseIfChanged(nameof(IsGatewayMode), IsGatewayMode);
        RaiseIfChanged(nameof(IsDownloadMode), IsDownloadMode);
        RaiseIfChanged(nameof(GatewayModeLabel), GatewayModeLabel);
        RaiseIfChanged(nameof(CanToggleBoost), CanToggleBoost);
        RaiseIfChanged(nameof(CanSwitchMode), CanSwitchMode);
        RaiseIfChanged(nameof(CanChangeDownloadTag), CanChangeDownloadTag);
        RaiseIfChanged(nameof(Headline), Headline);
        RaiseIfChanged(nameof(Subtitle), Subtitle);
        RaiseIfChanged(nameof(BoostButtonText), BoostButtonText);
        RaiseIfChanged(nameof(ElapsedText), ElapsedText);
        RaiseIfChanged(nameof(ShowLiveConsoleSummary), ShowLiveConsoleSummary);
        RaiseIfChanged(nameof(SetupCardTitle), SetupCardTitle);
        RaiseIfChanged(nameof(NextStepHint), NextStepHint);
        RaiseIfChanged(nameof(ServiceLabel), ServiceLabel);
        RaiseIfChanged(nameof(PcStateText), PcStateText);
        RaiseIfChanged(nameof(ConsoleStateText), ConsoleStateText);
        RaiseIfChanged(nameof(NodeStateText), NodeStateText);
        RaiseIfChanged(nameof(DownRateText), DownRateText);
        RaiseIfChanged(nameof(UpRateText), UpRateText);

        var hist = ThroughputHistory;
        var throughputSig = hist.Count > 0
            ? (hist.Count, hist[^1].At, hist[^1].Down, hist[^1].Up)
            : (0, 0L, 0L, 0L);
        if (throughputSig != _lastThroughputSig)
        {
            _lastThroughputSig = throughputSig;
            Raise(nameof(ThroughputHistory));
        }

        RaiseIfChanged(nameof(ShowPulseStrip), ShowPulseStrip);
        RaiseIfChanged(nameof(ProbeKindText), ProbeKindText);
        RaiseIfChanged(nameof(PulseRttText), PulseRttText);
        RaiseIfChanged(nameof(PulseAvgText), PulseAvgText);
        RaiseIfChanged(nameof(PulseJitterText), PulseJitterText);
        RaiseIfChanged(nameof(PulseLossText), PulseLossText);
        RaiseIfChanged(nameof(PulseLockNote), PulseLockNote);

        var pts = PulsePoints;
        var pulseSig = pts.Count > 0
            ? (pts.Count, pts[^1].At, pts[^1].RttMs)
            : (0, 0L, 0L);
        if (pulseSig != _lastPulseSig)
        {
            _lastPulseSig = pulseSig;
            Raise(nameof(PulsePoints));
        }

        RaiseIfChanged(nameof(IsSplitActive), IsSplitActive);
        RaiseIfChanged(nameof(StrategyButtonText), StrategyButtonText);
        RaiseIfChanged(nameof(IsCurrentFavorite), IsCurrentFavorite);
        RaiseIfChanged(nameof(FavoriteButtonText), FavoriteButtonText);
        RaiseIfChanged(nameof(ShowFavoriteButton), ShowFavoriteButton);
        RaiseIfChanged(nameof(SmartButtonText), SmartButtonText);
        RaiseIfChanged(nameof(HasNodes), HasNodes);
        RaiseIfChanged(nameof(HasSessions), HasSessions);
        RaiseIfChanged(nameof(ShowEditAddressButton), ShowEditAddressButton);
        RaiseIfChanged(nameof(IsDownloadScene), IsDownloadScene);
        RaiseIfChanged(nameof(IsGameScene), IsGameScene);
        RaiseIfChanged(nameof(SelectedDownloadTag), SelectedDownloadTag);
        RaiseIfChanged(nameof(NodeListTitle), NodeListTitle);
        RaiseIfChanged(nameof(NodeCountText), NodeCountText);
        RaiseIfChanged(nameof(ExpandButtonText), ExpandButtonText);
        RaiseIfChanged(nameof(ShowExpandButton), ShowExpandButton);
        RaiseIfChanged(nameof(MetaColumnHeader), MetaColumnHeader);
        RaiseIfChanged(nameof(QualityColumnHeader), QualityColumnHeader);
        RaiseIfChanged(nameof(DelayColumnHeader), DelayColumnHeader);
        RaiseIfChanged(nameof(IsBatchRunning), IsBatchRunning);
        RaiseIfChanged(nameof(BatchButtonText), BatchButtonText);
        RaiseIfChanged(nameof(ShowBatchButton), ShowBatchButton);
        RaiseIfChanged(nameof(EmptyNodesText), EmptyNodesText);
        RaiseIfChanged(nameof(FooterHintText), FooterHintText);
    }

    private void RebuildSetupRows()
    {
        var next = new List<KeyValueRow>(4);
        if (ShowLiveConsoleSummary && _status.Console is { } c)
        {
            next.Add(new KeyValueRow("主机 IP", _status.Net.SuggestedNsIp, copyable: true));
            next.Add(new KeyValueRow("TCP / UDP", $"{c.Tcp} / {c.Udp}"));
            next.Add(new KeyValueRow("下载均速", FormatRate(c.AverageBps)));
            next.Add(new KeyValueRow("本次下载", $"{c.Bytes / 1_000_000.0:0.0} MB"));

            NextStepHint = Scene == "game"
                ? (c.Udp > 0 ? "已观察到 Switch 游戏 UDP 流量" : "尚未观察到主机 UDP 流量，请在主机测试连接")
                : (c.DownBps > 50_000 ? "正在高速下载 · 配网参数见教程" : (_quietAlertShown ? "下载已安静 1 分钟，请在主机确认进度" : "请在主机确认下载进度"));
        }
        else if (IsDownloadMode)
        {
            next.Add(new KeyValueRow("Switch 实际 IP", string.IsNullOrEmpty(_status.Net.SuggestedNsIp) ? "待填写" : _status.Net.SuggestedNsIp, copyable: true));
            next.Add(new KeyValueRow("代理服务器", string.IsNullOrEmpty(_status.Net.PcIp) ? "—" : _status.Net.PcIp, copyable: true));
            next.Add(new KeyValueRow("代理端口", _status.ProxyPort.ToString(), copyable: true));
            next.Add(new KeyValueRow("网关 / DNS", "保持自动获取"));
            NextStepHint = "Switch Wi-Fi 开启代理服务器，无需认证；结束后请关闭代理。";
        }
        else
        {
            next.Add(new KeyValueRow("IP 地址", string.IsNullOrEmpty(_status.Net.SuggestedNsIp) ? "—" : _status.Net.SuggestedNsIp, copyable: true));
            next.Add(new KeyValueRow("子网掩码", string.IsNullOrEmpty(_status.Net.SubnetMask) ? "—" : _status.Net.SubnetMask, copyable: true));
            next.Add(new KeyValueRow("网关 (电脑)", string.IsNullOrEmpty(_status.Net.PcIp) ? "—" : _status.Net.PcIp, copyable: true));
            next.Add(new KeyValueRow("首选 DNS", string.IsNullOrEmpty(_status.SwitchDns) ? WinkModes.SwitchFallbackDns : _status.SwitchDns, copyable: true));
            NextStepHint = "Switch 手动填写以上参数，代理设为关闭；停止加速前请切回日常 Wi-Fi。";
        }

        if (SetupRows.Count == next.Count)
        {
            var same = true;
            for (var i = 0; i < next.Count; i++)
            {
                if (SetupRows[i].Key != next[i].Key ||
                    SetupRows[i].Value != next[i].Value ||
                    SetupRows[i].Copyable != next[i].Copyable)
                {
                    same = false;
                    break;
                }
            }
            if (same) return;
        }

        SetupRows.Clear();
        foreach (var row in next) SetupRows.Add(row);
    }

    private void RefreshAllNodeTags()
    {
        var tags = _status.Nodes.Select(n => n.Tag).ToList();
        if (AllNodeTags.SequenceEqual(tags)) return;
        AllNodeTags.Clear();
        foreach (var t in tags) AllNodeTags.Add(t);
    }

    public List<ProxyNode> SceneNodes() =>
        _status.Nodes.Where(n => Scene == "download" || n.SupportsUdp).ToList();

    public List<ProxyNode> FilteredNodes()
    {
        var candidates = SceneNodes();
        List<ProxyNode> rows;
        if (Expanded)
        {
            var term = SearchText.Trim();
            rows = string.IsNullOrEmpty(term)
                ? [.. candidates]
                : candidates.Where(n =>
                    n.Tag.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || n.Region.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || n.Type.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (RegionCodes.TryGetValue(n.Region, out var code) && code.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        }
        else
        {
            rows = Shortlist(candidates, _status.SelectedTag);
        }

        if (SortBy != "default")
        {
            var desc = (SortBy == "quality" && Scene == "download") != SortReversed;
            rows.Sort((a, b) =>
            {
                var x = SortMetric(a.Tag);
                var y = SortMetric(b.Tag);
                if (!x.HasValue) return y.HasValue ? 1 : 0;
                if (!y.HasValue) return -1;
                return desc ? y.Value.CompareTo(x.Value) : x.Value.CompareTo(y.Value);
            });
        }
        return rows;
    }

    private double? SortMetric(string tag)
    {
        if (SortBy == "quality")
        {
            if (Scene == "game")
                return _measurements.TryGetValue(tag, out var m) && m.SpreadMs.HasValue ? m.SpreadMs.Value : null;
            return _status.Console?.Peaks.TryGetValue(tag, out var p) == true && p > 0 ? p : null;
        }
        return _measurements.TryGetValue(tag, out var md) && md.DelayMs.HasValue ? md.DelayMs.Value : null;
    }

    private List<ProxyNode> Shortlist(List<ProxyNode> nodes, string selectedTag)
    {
        static int Rank(ProxyNode n)
        {
            var idx = Array.IndexOf(RegionPriority, n.Region);
            return idx < 0 ? RegionPriority.Length : idx;
        }

        var eligible = nodes.Where(n => n.SupportsUdp).ToList();
        var pool = (Scene == "game" && eligible.Count > 0 ? eligible : [.. nodes]).OrderBy(Rank).ToList();
        var picked = new List<ProxyNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(ProxyNode? n) { if (n is not null && seen.Add(n.Tag)) picked.Add(n); }

        Add(nodes.FirstOrDefault(n => n.Tag == selectedTag));
        if (_status.Favorites is not null)
        {
            foreach (var n in nodes.Where(x => _status.Favorites.Contains(x.Tag))) Add(n);
        }
        if (_status.Learned.TryGetValue(Scene, out var learnedTag))
            Add(nodes.FirstOrDefault(n => n.Tag == learnedTag));

        var areas = new HashSet<string>(picked.Select(p => p.Region));
        foreach (var n in pool)
        {
            if (areas.Add(n.Region)) Add(n);
        }
        foreach (var n in pool) Add(n);
        return picked.Take(4).ToList();
    }

    public void ForceRefreshThemeBindings()
    {
        _propCache.Remove(nameof(NoticeIsBlocking));
        Raise(nameof(NoticeIsBlocking));
    }

    public void RefreshNodes()
    {
        var rows = FilteredNodes();
        var learnedBest = _status.Learned.TryGetValue(Scene, out var b) ? b : "";

        var sameOrder = VisibleNodes.Count == rows.Count;
        if (sameOrder)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (VisibleNodes[i].Tag != rows[i].Tag)
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (!sameOrder) VisibleNodes.Clear();

        for (var i = 0; i < rows.Count; i++)
        {
            var node = rows[i];
            var isFav = _status.Favorites?.Contains(node.Tag) == true;
            var active = node.Tag == _status.SelectedTag;
            var meta = Expanded ? node.Type.ToUpperInvariant() : ((isFav ? "★ " : "") + node.Region);
            var usage = IsDownloadMode ? "HTTP 下载" : (node.SupportsUdp ? "下载与联机" : "仅下载");
            if (node.Tag == learnedBest) usage = "历史优选";
            else if (isFav) usage = "★ 收藏";

            string metricText;
            if (Scene == "game")
                metricText = _measurements.TryGetValue(node.Tag, out var mg) && mg.SpreadMs.HasValue ? $"{mg.SpreadMs} ms" : "—";
            else
                metricText = _status.Console?.Peaks.TryGetValue(node.Tag, out var pk) == true && pk > 0 ? FormatRate(pk) : "—";

            string delayText = "测延迟", delayState = "idle";
            if (_measurements.TryGetValue(node.Tag, out var m))
            {
                if (m.Pending) { delayText = "检测中"; delayState = "pending"; }
                else if (m.DelayMs.HasValue) { delayText = $"{m.DelayMs} ms"; delayState = "ok"; }
                else { delayText = "失败"; delayState = "error"; }
            }

            var actionText = active ? (_status.Running ? "使用中" : "已选中") : "选择";

            if (sameOrder)
            {
                var vm = VisibleNodes[i];
                vm.IsSelected = active;
                vm.IsFavorite = isFav;
                vm.MetaText = meta;
                vm.MetricText = metricText;
                vm.DelayText = delayText;
                vm.DelayState = delayState;
                vm.UsageText = usage;
                vm.ActionText = actionText;
            }
            else
            {
                VisibleNodes.Add(new NodeRowViewModel
                {
                    Tag = node.Tag,
                    DisplayName = StripFlagPrefix(node.Tag),
                    RegionCode = RegionCodes.TryGetValue(node.Region, out var rc) ? rc : "•",
                    Region = node.Region,
                    Protocol = node.Type.ToUpperInvariant(),
                    SupportsUdp = node.SupportsUdp,
                    IsSelected = active,
                    IsFavorite = isFav,
                    MetaText = meta,
                    MetricText = metricText,
                    DelayText = delayText,
                    DelayState = delayState,
                    UsageText = usage,
                    ActionText = actionText,
                });
            }
        }

        RaiseIfChanged(nameof(NodeCountText), NodeCountText);
        RaiseIfChanged(nameof(HasVisibleNodes), HasVisibleNodes);
        RaiseIfChanged(nameof(ShowEmptyNodes), ShowEmptyNodes);
        RaiseIfChanged(nameof(ShowExpandButton), ShowExpandButton);
        RaiseIfChanged(nameof(NodeListTitle), NodeListTitle);
        RaiseIfChanged(nameof(MetaColumnHeader), MetaColumnHeader);
        RaiseIfChanged(nameof(QualityColumnHeader), QualityColumnHeader);
        RaiseIfChanged(nameof(DelayColumnHeader), DelayColumnHeader);
    }

    public void ToggleSort(string field)
    {
        SortReversed = SortBy == field && !SortReversed;
        SortBy = field;
        RefreshNodes();
    }

    private string SortArrow(string field)
    {
        if (SortBy != field) return " ↕";
        var asc = (field == "delay" || Scene == "game") != SortReversed;
        return asc ? " ↑" : " ↓";
    }

    // --- Core Actions ---

    public async Task<(bool Ok, string Message)> ToggleBoostAsync()
    {
        if (Busy) return (false, "");
        Busy = true;
        try
        {
            if (_status.Running)
            {
                CancelBatch();
                await _controller.StopBoostAsync();
                var msg = IsDownloadMode ? "轻量下载代理已停止，请关闭 Switch 代理" : "主机网关已停止，请切回日常 Wi-Fi";
                ShowToast(msg);
                return (true, msg);
            }
            else
            {
                await _controller.StartBoostAsync();
                _dismissedRecoveryNote = true;
                var msg = IsDownloadMode ? "轻量下载代理已开启" : "Switch 主机网关已开启";
                ShowToast(msg);
                return (true, msg);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
            return (false, ex.Message);
        }
        finally
        {
            Busy = false;
            await RefreshStatusAsync();
        }
    }

    public async Task SwitchEngineModeAsync(string mode)
    {
        if (Busy || _status.Running || _status.Mode == mode) return;
        Busy = true;
        try
        {
            await _controller.UpdateSettingsAsync(new SettingsUpdateRequest { Mode = mode }, isLocal: true);
            ShowToast(mode == WinkModes.DownloadProxy
                ? "已切到轻量下载，Switch 请使用路由器网关与 HTTP 代理"
                : "已切到主机网关，请关闭 Switch 代理并按提示填写网关与 DNS");
        }
        catch (Exception ex) { ShowToast(ex.Message); }
        finally { Busy = false; await RefreshStatusAsync(); }
    }

    public async Task<bool> SelectNodeAsync(string tag, bool download = false)
    {
        if (Busy) return false;
        Busy = true;
        try
        {
            await _controller.SelectPathAsync(tag, download);
            ShowToast(download ? $"已切换下载线路：{tag}" : $"已选择线路：{tag}");
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
            return false;
        }
        finally { Busy = false; await RefreshStatusAsync(); }
    }

    public async Task ToggleFavoriteAsync()
    {
        var tag = _status.SelectedTag;
        if (Busy || _status.Running || string.IsNullOrEmpty(tag)) return;
        var favs = new List<string>(_status.Favorites ?? []);
        if (!favs.Remove(tag)) favs.Add(tag);
        Busy = true;
        try
        {
            await _controller.UpdateSettingsAsync(new SettingsUpdateRequest { Favorites = favs }, isLocal: true);
        }
        catch (Exception ex) { ShowToast(ex.Message); }
        finally { Busy = false; await RefreshStatusAsync(); }
    }

    public async Task<(bool Ok, string Summary)> CheckCurrentRouteAsync()
    {
        var node = SelectedNode;
        if (node is null)
        {
            const string msg = "请先选择一条可用线路";
            ShowToast(msg);
            return (false, msg);
        }
        if (Busy) return (false, "正在处理其他操作");
        if (_status.Running)
        {
            var ms = await ProbeSingleNodeAsync(node);
            return ms.HasValue ? (true, $"HTTP {ms.Value} ms") : (false, "HTTP 检测超时");
        }

        Busy = true;
        _measurements[node.Tag] = new NodeMeasurement { Pending = true };
        RefreshView();
        try
        {
            var ms = await _controller.PreflightAsync(node.Tag);
            _measurements[node.Tag] = new NodeMeasurement { DelayMs = ms, Count = 1, Total = 1 };
            var msg = $"当前线路 HTTP 延迟 {ms} ms";
            ShowToast(msg);
            return (true, msg);
        }
        catch (Exception ex)
        {
            _measurements[node.Tag] = new NodeMeasurement { DelayMs = null, Count = 0, Total = 1 };
            ShowToast(ex.Message);
            return (false, ex.Message);
        }
        finally
        {
            Busy = false;
            await RefreshStatusAsync();
        }
    }

    public async Task<int?> ProbeSingleNodeAsync(ProxyNode node, CancellationToken ct = default)
    {
        if (!_status.Running)
        {
            ShowToast("请先开启加速后再测节点延迟，或点「线路检测」预检当前线路");
            return null;
        }

        var probesPerNode = Scene == "game" ? 3 : 1;
        _measurements[node.Tag] = new NodeMeasurement { Pending = true };
        RefreshNodes();
        RaiseIfChanged(nameof(NodeStateText), NodeStateText);

        var samples = new List<int>(probesPerNode);
        for (var i = 0; i < probesPerNode && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var ms = await _controller.TestDelayAsync(node.Tag, ct);
                if (ms > 0) samples.Add(ms);
            }
            catch { }
        }

        if (ct.IsCancellationRequested)
        {
            if (_measurements.TryGetValue(node.Tag, out var cur) && cur.Pending)
                _measurements.Remove(node.Tag);
            RefreshNodes();
            return null;
        }

        samples.Sort();
        int? median = samples.Count > 0 ? (samples[samples.Count / 2] + samples[(samples.Count - 1) / 2]) / 2 : null;
        int? spread = samples.Count >= 2 ? samples[^1] - samples[0] : null;
        _measurements[node.Tag] = new NodeMeasurement
        {
            DelayMs = median,
            SpreadMs = spread,
            Count = samples.Count,
            Total = probesPerNode,
        };
        RefreshNodes();
        RaiseIfChanged(nameof(NodeStateText), NodeStateText);
        return median;
    }

    public async Task ToggleBatchMeasureAsync()
    {
        if (IsBatchRunning)
        {
            CancelBatch();
            RefreshView();
            return;
        }
        await MeasureNodesAsync(FilteredNodes());
    }

    public async Task MeasureNodesAsync(List<ProxyNode> targets)
    {
        if (!_status.Running)
        {
            ShowToast("请先开启加速后再测节点延迟，或点「线路检测」预检当前线路");
            return;
        }
        if (targets.Count == 0) return;
        CancelBatch();

        var gen = Interlocked.Increment(ref _batchGen);
        var cts = new CancellationTokenSource();
        _batchCts = cts;
        _batchDone = 0;
        _batchTotal = targets.Count;
        var probesPerNode = Scene == "game" ? 3 : 1;
        RefreshView();

        try
        {
            using var gate = new SemaphoreSlim(Math.Min(4, targets.Count));
            var tasks = targets.Select(async node =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    if (cts.IsCancellationRequested || Volatile.Read(ref _batchGen) != gen) return;
                    var prev = _measurements.TryGetValue(node.Tag, out var existing) && !existing.Pending ? existing : null;
                    _measurements[node.Tag] = new NodeMeasurement { Pending = true };
                    System.Windows.Application.Current?.Dispatcher.InvokeAsync(RefreshNodes);

                    var samples = new List<int>(probesPerNode);
                    for (var i = 0; i < probesPerNode && !cts.IsCancellationRequested; i++)
                    {
                        try
                        {
                            var ms = await _controller.TestDelayAsync(node.Tag, cts.Token);
                            if (ms > 0) samples.Add(ms);
                        }
                        catch { }
                    }

                    if (Volatile.Read(ref _batchGen) != gen) return;

                    if (cts.IsCancellationRequested)
                    {
                        // Restore prior valid measurement instead of wiping it on cancellation.
                        if (prev is not null) _measurements[node.Tag] = prev;
                        else _measurements.Remove(node.Tag);
                        return;
                    }

                    samples.Sort();
                    int? median = samples.Count > 0 ? (samples[samples.Count / 2] + samples[(samples.Count - 1) / 2]) / 2 : null;
                    int? spread = samples.Count >= 2 ? samples[^1] - samples[0] : null;
                    _measurements[node.Tag] = new NodeMeasurement
                    {
                        DelayMs = median,
                        SpreadMs = spread,
                        Count = samples.Count,
                        Total = probesPerNode,
                    };
                    Interlocked.Increment(ref _batchDone);
                    System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        RefreshNodes();
                        RaiseIfChanged(nameof(BatchButtonText), BatchButtonText);
                        RaiseIfChanged(nameof(NodeStateText), NodeStateText);
                    });
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_batchCts == cts) _batchCts = null;
            cts.Dispose();
            RefreshView();
        }
    }

    public void CancelBatch()
    {
        Interlocked.Increment(ref _batchGen);
        try { _batchCts?.Cancel(); } catch { }
        _batchCts = null;
    }

    public async Task CancelIdleCountdownAsync()
    {
        if (_status.StartedAt <= 0) return;
        try
        {
            await _controller.CancelIdleAsync(_status.StartedAt);
            ShowToast("已取消本次空闲自动停止");
        }
        catch (Exception ex) { ShowToast(ex.Message); }
        await RefreshStatusAsync();
    }

    public List<string> PickSmartCandidates()
    {
        var nodes = FilteredNodes();
        var tags = nodes.Take(6).Select(n => n.Tag).ToList();
        var split = Scene == "download" && IsSplitActive;
        var current = split ? _status.DownloadTag : _status.SelectedTag;
        if (!Expanded)
        {
            var pool = SceneNodes();
            var learned = _status.Learned.TryGetValue(Scene, out var l) ? l : "";
            foreach (var extra in new[] { current, learned })
            {
                if (!string.IsNullOrEmpty(extra) && !tags.Contains(extra) && pool.Any(n => n.Tag == extra))
                    tags.Add(extra);
            }
            var region = SelectedNode?.Region;
            var nearby = pool.FirstOrDefault(n => n.Region == region && !tags.Contains(n.Tag));
            if (Scene == "game" && nearby is not null)
            {
                if (tags.Count >= 6) tags.RemoveAt(3);
                tags.Add(nearby.Tag);
            }
        }
        return tags.Take(6).ToList();
    }

    public static string FormatRate(long bps)
    {
        if (bps <= 0) return "0 KB/s";
        if (bps >= 1_048_576) return $"{bps / 1_048_576.0:0.00} MB/s";
        if (bps >= 1024) return $"{bps / 1024.0:0} KB/s";
        return $"{bps} B/s";
    }

    private static string StripFlagPrefix(string tag)
    {
        if (tag.Length >= 4 && char.IsHighSurrogate(tag[0]) && char.IsHighSurrogate(tag[2]))
            return tag[4..].TrimStart();
        return tag;
    }
}

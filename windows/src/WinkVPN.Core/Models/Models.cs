using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WinkVPN.Core.Models;

public static class WinkModes
{
    public const string ConsoleOnly = "console_only";
    public const string GlobalRule = "global_rule";
    public const string DownloadProxy = "download_proxy";
    public const string SwitchFallbackDns = "8.8.8.8";
}

public static class WinkJson
{
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };
}

public sealed class ProxyNode
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("server")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Server { get; set; }

    [JsonPropertyName("server_port")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ServerPort { get; set; }

    [JsonPropertyName("supports_udp")]
    public bool SupportsUdp { get; set; }

    [JsonPropertyName("category")]
    public string Category { get; set; } = "download";

    [JsonPropertyName("region")]
    public string Region { get; set; } = "其他";

    [JsonPropertyName("tags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tags { get; set; }

    [JsonPropertyName("outbound")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Outbound { get; set; }

    public ProxyNode Clone(bool includeSensitive = true) => new()
    {
        Tag = Tag,
        Type = Type,
        Server = includeSensitive ? Server : null,
        ServerPort = includeSensitive ? ServerPort : 0,
        SupportsUdp = SupportsUdp,
        Category = Category,
        Region = Region,
        Tags = Tags is null ? null : [.. Tags],
        Outbound = includeSensitive && Outbound is not null ? Outbound.DeepClone().AsObject() : null,
    };
}

public sealed class FetchResult
{
    [JsonPropertyName("format")]
    public string Format { get; set; } = "";

    [JsonPropertyName("nodes")]
    public List<ProxyNode> Nodes { get; set; } = [];
}

public sealed class AutomationSettings
{
    [JsonPropertyName("stop_idle")]
    public bool StopIdle { get; set; }

    [JsonPropertyName("on_connect")]
    public bool OnConnect { get; set; }

    public AutomationSettings Clone() => new() { StopIdle = StopIdle, OnConnect = OnConnect };
}

public sealed class SessionLine
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = "";

    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    [JsonPropertyName("millis")]
    public long Millis { get; set; }

    [JsonPropertyName("peak_bps")]
    public long PeakBps { get; set; }

    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Source { get; set; }

    [JsonPropertyName("samples")]
    public int Samples { get; set; }

    [JsonPropertyName("avg_ms")]
    public long AvgMs { get; set; }

    [JsonPropertyName("jitter_ms")]
    public long JitterMs { get; set; }

    [JsonPropertyName("loss_rate")]
    public double LossRate { get; set; }

    public SessionLine Clone() => new()
    {
        Tag = Tag, Bytes = Bytes, Millis = Millis, PeakBps = PeakBps,
        Source = Source, Samples = Samples, AvgMs = AvgMs, JitterMs = JitterMs, LossRate = LossRate,
    };
}

public sealed class SessionRecord
{
    [JsonPropertyName("at")]
    public long At { get; set; }

    [JsonPropertyName("game")]
    public string Game { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "";

    [JsonPropertyName("main")]
    public string Main { get; set; } = "";

    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    [JsonPropertyName("average_bps")]
    public long AverageBps { get; set; }

    [JsonPropertyName("failed")]
    public bool Failed { get; set; }

    [JsonPropertyName("lines")]
    public List<SessionLine> Lines { get; set; } = [];

    public SessionRecord Clone() => new()
    {
        At = At, Game = Game, Mode = Mode, Main = Main,
        Bytes = Bytes, AverageBps = AverageBps, Failed = Failed,
        Lines = Lines.Select(l => l.Clone()).ToList(),
    };
}

public sealed class Settings
{
    [JsonPropertyName("automation")]
    public AutomationSettings Automation { get; set; } = new();

    [JsonPropertyName("sessions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SessionRecord>? Sessions { get; set; }

    [JsonPropertyName("download_tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string DownloadTag { get; set; } = "";

    [JsonPropertyName("split_download")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SplitDownload { get; set; }

    [JsonPropertyName("scene_preset")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string ScenePreset { get; set; } = "";

    [JsonPropertyName("game")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Game { get; set; } = "";

    [JsonPropertyName("auto_failover")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoFailover { get; set; }

    [JsonPropertyName("favorites")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Favorites { get; set; }

    [JsonPropertyName("console_mac")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string ConsoleMac { get; set; } = "";

    [JsonPropertyName("trusted_ips")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TrustedIps { get; set; }

    [JsonPropertyName("sub_url")]
    public string SubUrl { get; set; } = "";

    [JsonPropertyName("sub_format")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string SubFormat { get; set; } = "";

    [JsonPropertyName("nodes")]
    public List<ProxyNode> Nodes { get; set; } = [];

    [JsonPropertyName("selected_tag")]
    public string SelectedTag { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = WinkModes.ConsoleOnly;

    [JsonPropertyName("http_port")]
    public int HttpPort { get; set; } = 17890;

    [JsonPropertyName("proxy_port")]
    public int ProxyPort { get; set; } = 17891;

    [JsonPropertyName("clash_api_port")]
    public int ClashApiPort { get; set; } = 19090;

    [JsonPropertyName("custom_switch_ip")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string CustomSwitchIp { get; set; } = "";

    [JsonPropertyName("last_updated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string LastUpdated { get; set; } = "";

    [JsonPropertyName("theme")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Theme { get; set; } = "tide";

    public Settings Clone() => new()
    {
        Automation = Automation?.Clone() ?? new AutomationSettings(),
        Sessions = Sessions?.Select(s => s.Clone()).ToList(),
        DownloadTag = DownloadTag ?? "",
        SplitDownload = SplitDownload,
        ScenePreset = ScenePreset ?? "",
        Game = Game ?? "",
        AutoFailover = AutoFailover,
        Favorites = Favorites is null ? null : [.. Favorites],
        ConsoleMac = ConsoleMac ?? "",
        TrustedIps = TrustedIps is null ? null : [.. TrustedIps],
        SubUrl = SubUrl ?? "",
        SubFormat = SubFormat ?? "",
        Nodes = Nodes?.Select(n => n.Clone()).ToList() ?? [],
        SelectedTag = SelectedTag ?? "",
        Mode = string.IsNullOrEmpty(Mode) ? WinkModes.ConsoleOnly : Mode,
        HttpPort = HttpPort > 0 ? HttpPort : 17890,
        ProxyPort = ProxyPort > 0 ? ProxyPort : 17891,
        ClashApiPort = ClashApiPort > 0 ? ClashApiPort : 19090,
        CustomSwitchIp = CustomSwitchIp ?? "",
        LastUpdated = LastUpdated ?? "",
        Theme = string.IsNullOrEmpty(Theme) ? "tide" : Theme,
    };
}

public sealed class NetInfo
{
    [JsonPropertyName("interface_name")]
    public string InterfaceName { get; set; } = "";

    [JsonPropertyName("interface_index")]
    public int InterfaceIndex { get; set; }

    [JsonPropertyName("pc_ip")]
    public string PcIp { get; set; } = "";

    [JsonPropertyName("subnet_mask")]
    public string SubnetMask { get; set; } = "";

    [JsonPropertyName("router_gateway")]
    public string RouterGateway { get; set; } = "";

    [JsonPropertyName("mac")]
    public string Mac { get; set; } = "";

    [JsonPropertyName("suggested_ns_ip")]
    public string SuggestedNsIp { get; set; } = "";

    [JsonPropertyName("is_admin")]
    public bool IsAdmin { get; set; }

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "windows";

    public NetInfo Clone() => new()
    {
        InterfaceName = InterfaceName,
        InterfaceIndex = InterfaceIndex,
        PcIp = PcIp,
        SubnetMask = SubnetMask,
        RouterGateway = RouterGateway,
        Mac = Mac,
        SuggestedNsIp = SuggestedNsIp,
        IsAdmin = IsAdmin,
        Platform = Platform,
    };
}

public sealed class LinkStatus
{
    [JsonPropertyName("route_interface")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? RouteInterface { get; set; }

    [JsonPropertyName("lan_ready")]
    public bool LanReady { get; set; }

    [JsonPropertyName("address_valid")]
    public bool AddressValid { get; set; }

    [JsonPropertyName("lan_forwarding")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LanForwarding { get; set; }

    [JsonPropertyName("tun_forwarding")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TunForwarding { get; set; }

    [JsonPropertyName("other_route")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? OtherRoute { get; set; }
}

public sealed class ConflictItem
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = "";

    [JsonPropertyName("level")]
    public string Level { get; set; } = "warn";

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";

    [JsonPropertyName("advice")]
    public string Advice { get; set; } = "";
}

public sealed class LanDevice
{
    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("mac")]
    public string Mac { get; set; } = "";

    [JsonPropertyName("vendor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Vendor { get; set; }

    [JsonPropertyName("is_nintendo")]
    public bool IsNintendo { get; set; }

    [JsonPropertyName("selected")]
    public bool Selected { get; set; }

    [JsonPropertyName("remembered")]
    public bool Remembered { get; set; }

    [JsonPropertyName("recent")]
    public bool Recent { get; set; }
}

public sealed class TrafficStats
{
    [JsonPropertyName("up_bps")]
    public long UpBps { get; set; }

    [JsonPropertyName("down_bps")]
    public long DownBps { get; set; }
}

public sealed class TransferStats
{
    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    [JsonPropertyName("millis")]
    public long Millis { get; set; }
}

public sealed class TrafficSample
{
    [JsonPropertyName("at")]
    public long At { get; set; }

    [JsonPropertyName("down")]
    public long Down { get; set; }

    [JsonPropertyName("up")]
    public long Up { get; set; }
}

public sealed class ConsoleStats
{
    [JsonPropertyName("match_pinned")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MatchPinned { get; set; }

    [JsonIgnore]
    public int UdpRun { get; set; }

    [JsonIgnore]
    public TimeSpan Measured { get; set; }

    [JsonPropertyName("download_active")]
    public int DownloadActive { get; set; }

    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    [JsonPropertyName("average_bps")]
    public long AverageBps { get; set; }

    [JsonPropertyName("transfers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, TransferStats>? Transfers { get; set; }

    [JsonPropertyName("active")]
    public int Active { get; set; }

    [JsonPropertyName("tcp")]
    public int Tcp { get; set; }

    [JsonPropertyName("udp")]
    public int Udp { get; set; }

    [JsonPropertyName("seen")]
    public bool Seen { get; set; }

    [JsonPropertyName("last_udp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long LastUdp { get; set; }

    [JsonPropertyName("last_active")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long LastActive { get; set; }

    [JsonPropertyName("down_bps")]
    public long DownBps { get; set; }

    [JsonPropertyName("up_bps")]
    public long UpBps { get; set; }

    [JsonPropertyName("history")]
    public List<TrafficSample> History { get; set; } = [];

    [JsonPropertyName("peaks")]
    public Dictionary<string, long> Peaks { get; set; } = new();
}

public sealed class HealthPoint
{
    [JsonPropertyName("at")]
    public long At { get; set; }

    [JsonPropertyName("rtt_ms")]
    public long RttMs { get; set; }

    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("loss_rate")]
    public double LossRate { get; set; }
}

public sealed class HealthSnapshot
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = "";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "http";

    [JsonPropertyName("state")]
    public string State { get; set; } = "pending";

    [JsonPropertyName("http_ms")]
    public int HttpMs { get; set; }

    [JsonPropertyName("rtt_ms")]
    public long RttMs { get; set; }

    [JsonPropertyName("avg_ms")]
    public long AvgMs { get; set; }

    [JsonPropertyName("jitter_ms")]
    public long JitterMs { get; set; }

    [JsonPropertyName("loss_rate")]
    public double LossRate { get; set; }

    [JsonPropertyName("bad_streak")]
    public int BadStreak { get; set; }

    [JsonPropertyName("history")]
    public List<HealthPoint> History { get; set; } = [];

    public HealthSnapshot Clone()
    {
        var history = new List<HealthPoint>(History.Count);
        foreach (var p in History)
            history.Add(new HealthPoint { At = p.At, RttMs = p.RttMs, Ok = p.Ok, LossRate = p.LossRate });
        return new HealthSnapshot
        {
            Tag = Tag, Source = Source, State = State, HttpMs = HttpMs,
            RttMs = RttMs, AvgMs = AvgMs, JitterMs = JitterMs, LossRate = LossRate,
            BadStreak = BadStreak,
            History = history,
        };
    }
}

public sealed class RouteRating
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = "";

    [JsonPropertyName("score")]
    public int Score { get; set; }

    [JsonPropertyName("rtt_ms")]
    public long RttMs { get; set; }

    [JsonPropertyName("jitter_ms")]
    public long JitterMs { get; set; }

    [JsonPropertyName("responses")]
    public int Responses { get; set; }

    [JsonPropertyName("http_ms")]
    public int HttpMs { get; set; }

    [JsonPropertyName("speed_bps")]
    public long SpeedBps { get; set; }

    [JsonPropertyName("hint")]
    public string Hint { get; set; } = "";
}

public sealed class NatResult
{
    [JsonPropertyName("nat_type")]
    public string NatType { get; set; } = "NAT F";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("supports_udp")]
    public bool SupportsUdp { get; set; }

    [JsonPropertyName("external_addr")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ExternalAddr { get; set; }

    [JsonPropertyName("rtt_ms")]
    public long RttMs { get; set; }

    [JsonPropertyName("detail")]
    public string Detail { get; set; } = "";

    public NatResult Clone() => new()
    {
        NatType = NatType, Label = Label, SupportsUdp = SupportsUdp,
        ExternalAddr = ExternalAddr, RttMs = RttMs, Detail = Detail,
    };
}

public sealed record QuickConfig
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "";

    [JsonPropertyName("selected")]
    public string Selected { get; init; } = "";

    [JsonPropertyName("last_updated")]
    public string LastUpdated { get; init; } = "";

    [JsonPropertyName("game")]
    public string Game { get; init; } = "";

    [JsonPropertyName("preset")]
    public string Preset { get; init; } = "";

    [JsonPropertyName("console")]
    public string Console { get; init; } = "";

    [JsonPropertyName("split")]
    public bool Split { get; init; }

    [JsonPropertyName("download")]
    public string Download { get; init; } = "";
}

public sealed class CheckResult
{
    [JsonPropertyName("level")]
    public string Level { get; set; } = "warn";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

public sealed class DiagnosticsResponse
{
    [JsonPropertyName("dns")]
    public CheckResult Dns { get; set; } = new();

    [JsonPropertyName("firewall")]
    public CheckResult Firewall { get; set; } = new();

    [JsonPropertyName("can_repair")]
    public bool CanRepair { get; set; }
}

public sealed class SmartSelectResult
{
    [JsonPropertyName("best")]
    public string Best { get; set; } = "";

    [JsonPropertyName("results")]
    public List<RouteRating> Results { get; set; } = [];

    [JsonPropertyName("rechecked")]
    public bool Rechecked { get; set; }
}

public sealed class RemoteAccessState
{
    [JsonPropertyName("pending")]
    public string Pending { get; set; } = "";

    [JsonPropertyName("trusted")]
    public List<string> Trusted { get; set; } = [];
}

public sealed class StatusResponse
{
    [JsonPropertyName("download_watch")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DownloadWatch { get; set; }

    [JsonPropertyName("idle_seconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int IdleSeconds { get; set; }

    [JsonPropertyName("automation")]
    public AutomationSettings Automation { get; set; } = new();

    [JsonPropertyName("automation_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? AutomationNote { get; set; }

    [JsonPropertyName("learned")]
    public Dictionary<string, string> Learned { get; set; } = new();

    [JsonPropertyName("quick_config")]
    public QuickConfig QuickConfig { get; set; } = new();

    [JsonPropertyName("recovery_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? RecoveryNote { get; set; }

    [JsonPropertyName("sessions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SessionRecord>? Sessions { get; set; }

    [JsonPropertyName("health")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HealthSnapshot? Health { get; set; }

    [JsonPropertyName("failover_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? FailoverNote { get; set; }

    [JsonPropertyName("line_locked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LineLocked { get; set; }

    [JsonPropertyName("download_tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? DownloadTag { get; set; }

    [JsonPropertyName("split_download")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SplitDownload { get; set; }

    [JsonPropertyName("scene_preset")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ScenePreset { get; set; }

    [JsonPropertyName("game")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Game { get; set; }

    [JsonPropertyName("auto_failover")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoFailover { get; set; }

    [JsonPropertyName("favorites")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Favorites { get; set; }

    [JsonPropertyName("conflicts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ConflictItem>? Conflicts { get; set; }

    [JsonPropertyName("running")]
    public bool Running { get; set; }

    [JsonPropertyName("started_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long StartedAt { get; set; }

    [JsonPropertyName("has_subscription")]
    public bool HasSubscription { get; set; }

    [JsonPropertyName("custom_switch_ip")]
    public string CustomSwitchIp { get; set; } = "";

    [JsonPropertyName("console_bound")]
    public bool ConsoleBound { get; set; }

    [JsonPropertyName("sub_format")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? SubFormat { get; set; }

    [JsonPropertyName("last_updated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? LastUpdated { get; set; }

    [JsonPropertyName("selected_tag")]
    public string SelectedTag { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = WinkModes.ConsoleOnly;

    [JsonPropertyName("http_port")]
    public int HttpPort { get; set; }

    [JsonPropertyName("proxy_port")]
    public int ProxyPort { get; set; }

    [JsonPropertyName("auto_start")]
    public bool AutoStart { get; set; }

    [JsonPropertyName("nodes")]
    public List<ProxyNode> Nodes { get; set; } = [];

    [JsonPropertyName("console")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConsoleStats? Console { get; set; }

    [JsonPropertyName("traffic")]
    public TrafficStats Traffic { get; set; } = new();

    [JsonPropertyName("net")]
    public NetInfo Net { get; set; } = new();

    [JsonPropertyName("nat")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NatResult? Nat { get; set; }

    [JsonPropertyName("dns_port_busy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DnsPortBusy { get; set; }

    [JsonPropertyName("dns_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? DnsNote { get; set; }

    [JsonPropertyName("switch_dns")]
    public string SwitchDns { get; set; } = "";

    [JsonPropertyName("core_failed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CoreFailed { get; set; }

    [JsonPropertyName("link")]
    public LinkStatus Link { get; set; } = new();
}

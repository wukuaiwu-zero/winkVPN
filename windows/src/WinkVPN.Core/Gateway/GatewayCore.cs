using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Gateway;

public sealed class HostSignals
{
    public bool Sdk { get; set; }
    public bool ActiveConsole { get; set; }
    public bool Ics { get; set; }
    public bool DnsBusy { get; set; }
    public bool OwnTun { get; set; }
    public List<string> Clients { get; set; } = [];
    public string Tunnel { get; set; } = "";
}

public sealed class CoreExitedException() : Exception("sing-box 进程已提前退出");

public interface IGatewayManager
{
    bool IsAdmin { get; }
    bool SupportsTun { get; }
    string Recover(string dataDir, string corePath);
    NetInfo InspectLan();
    LinkStatus InspectLink(NetInfo info, bool checkTun);
    HostSignals InspectHost(NetInfo info, bool running);
    List<LanDevice> GetDevices(NetInfo info, string selectedIp, string rememberedMac);
    void PrepareBeforeStart(int interfaceIndex, int httpPort);
    Task EnableTunForwardingAsync(Func<bool> isAlive, CancellationToken ct = default);
    void Cleanup();
    Task<(int Missing, Exception? Error)> CheckFirewallAsync(int webPort, int proxyPort, bool lite, bool dnsEnabled, bool repair, CancellationToken ct = default);
    bool IsAutoStartEnabled();
    void SetAutoStart(bool enabled);
    void RepairLogonLimit();
    void RelaunchAsAdmin(string extraArgs);
    void PowerControl(string action);
    bool SafeToSleep();
    Exception? ProbeDnsBind(string ip);
}

public sealed class ConflictMonitor
{
    private readonly object _lock = new();
    private DateTime _checked = DateTime.MinValue;
    private HostSignals _signals = new();
    private string _ip = "";
    private bool _running;

    public List<ConflictItem> Check(IGatewayManager gateway, NetInfo info, LinkStatus link, bool running, bool lite, bool refresh)
    {
        HostSignals signals;
        lock (_lock)
        {
            if (refresh || (DateTime.UtcNow - _checked) > TimeSpan.FromSeconds(5) || _ip != info.PcIp || _running != running)
            {
                _signals = gateway.InspectHost(info, running);
                _checked = DateTime.UtcNow;
                _ip = info.PcIp;
                _running = running;
            }
            signals = _signals;
        }
        return GatewayHelpers.EvaluateConflicts(signals, link, running, lite);
    }
}

public static class GatewayHelpers
{
    private const string NintendoOui =
        " 0009BF 001656 0017AB 00191D 0019FD 001AE9 001B7A 001BEA 001CBE 001DBC 001E35 001EA9 001F32 001FC5 " +
        "002147 0021BD 00224C 0022AA 0022D7 002331 0023CC 00241E 002444 0024F3 0025A0 002659 002709 0403D6 " +
        "08F78C 182A7B 1C4586 200BCF 201C3A 28CF51 2C10C1 3089EC 342FBD 34AF2C 387035 38C6CE 3CA9AB 4044F7 " +
        "40D28A 40F407 483177 48A5E7 48F1EB 4C306A 50236D 582F40 58B03E 58BDA3 5C0CE6 5C521E 601AC7 606BFF " +
        "64B5C6 702C09 7048F7 70F088 748469 74F9CA 7820A5 78818C 78A2A0 7CBB8A 80D2E5 84C065 8C56C5 8CCDE8 " +
        "904528 9458CB 948E6D 98415C 98B6E9 98E255 98E8FA 9CE635 A438CC A45C27 A4C0E1 A4C1E8 ACFAE4 B86870 " +
        "B87826 B88AEC B8AE6E BC744B BC89A6 BC9EBB BCCE25 C0A4CF C84805 C89143 CC5B31 CC9E00 CCFB65 D05509 " +
        "D4F057 D86B83 D86BF7 DC68EB DCCD18 E00C7F E0E751 E0EFBF E0F6B5 E84ECE E8A0CD E8DA20 ECC40D ";

    public static bool TryGetHostRange(string? pcIp, string? maskStr, out uint low, out uint high)
    {
        low = 0;
        high = 0;
        if (!TryParseIPv4Bytes(pcIp, out var ipBytes) || !TryParseIPv4Bytes(maskStr, out var maskBytes))
            return false;

        var maskVal = BinaryPrimitives.ReadUInt32BigEndian(maskBytes);
        var ones = CountValidMaskOnes(maskVal);
        if (ones < 1 || ones > 30) return false;

        var ipVal = BinaryPrimitives.ReadUInt32BigEndian(ipBytes);
        var network = ipVal & maskVal;
        var broadcast = network | ~maskVal;
        low = network + 1;
        high = broadcast - 1;
        return low <= high;
    }

    private static int CountValidMaskOnes(uint mask)
    {
        var ones = 0;
        var seenZero = false;
        for (var bit = 31; bit >= 0; bit--)
        {
            if (((mask >> bit) & 1u) != 0)
            {
                if (seenZero) return -1;
                ones++;
            }
            else
            {
                seenZero = true;
            }
        }
        return ones;
    }

    public static bool ValidSwitchIp(string? ip, NetInfo info)
    {
        if (string.IsNullOrEmpty(ip)) return false;
        if (!TryGetHostRange(info.PcIp, info.SubnetMask, out var low, out var high)) return false;
        if (!TryParseIPv4Bytes(ip, out var bytes)) return false;
        var canonical = new IPAddress(bytes).ToString();
        if (canonical != ip || ip == info.PcIp || ip == info.RouterGateway) return false;
        var v = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        return v >= low && v <= high;
    }

    public static string SuggestSwitchIp(string pcIp, string maskStr, string routerIp)
    {
        if (!TryGetHostRange(pcIp, maskStr, out var low, out var high)) return "";
        if (!TryParseIPv4Bytes(pcIp, out var bytes)) return "";
        bytes[3] = 210;
        var candidate = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (candidate > high || candidate < low) candidate = high;

        var buf = new byte[4];
        for (var i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(buf, candidate);
            var s = new IPAddress(buf).ToString();
            if (s != pcIp && s != routerIp) return s;
            candidate = candidate == high ? low : candidate + 1;
        }
        return "";
    }

    public static List<LanDevice> FilterAndSortDevices(IEnumerable<LanDevice> rows, NetInfo info, string selectedIp, string rememberedMac)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hostMac = (info.Mac ?? "").Replace('-', ':').ToUpperInvariant();
        var remMac = (rememberedMac ?? "").Replace('-', ':').ToUpperInvariant();
        var result = new List<LanDevice>();

        foreach (var d in rows)
        {
            if (!TryNormalizeMac(d.Mac, out var normMac, out var firstByte)) continue;
            if ((firstByte & 1) != 0 || normMac == "00:00:00:00:00:00") continue;
            if (!ValidSwitchIp(d.Ip, info) || !seen.Add(d.Ip)) continue;
            if (normMac == hostMac) continue;

            var oui = normMac[..8].Replace(":", "");
            var isNintendo = NintendoOui.Contains($" {oui} ", StringComparison.Ordinal);
            result.Add(new LanDevice
            {
                Ip = d.Ip,
                Mac = normMac,
                IsNintendo = isNintendo,
                Vendor = isNintendo ? "Nintendo" : null,
                Selected = d.Ip == selectedIp,
                Remembered = !string.IsNullOrEmpty(remMac) && normMac == remMac,
                Recent = d.Recent,
            });
        }

        result.Sort((a, b) =>
        {
            if (a.Remembered != b.Remembered) return a.Remembered ? -1 : 1;
            if (a.IsNintendo != b.IsNintendo) return a.IsNintendo ? -1 : 1;
            if (a.Recent != b.Recent) return a.Recent ? -1 : 1;
            return 0;
        });
        return result;
    }

    public static (string Ip, bool Online, string? Error) ResolveConsole(List<LanDevice> devices, string savedIp, string mac)
    {
        if (string.IsNullOrEmpty(mac))
            return (savedIp, false, null);

        var ip = "";
        var conflict = false;
        foreach (var d in devices)
        {
            if (!d.Recent) continue;
            if (!string.Equals(d.Mac, mac, StringComparison.OrdinalIgnoreCase))
            {
                if (d.Ip == savedIp) conflict = true;
                continue;
            }
            if (!string.IsNullOrEmpty(ip) && ip != d.Ip)
                return (savedIp, false, "主机 MAC 对应多个活跃地址，请重新确认");
            ip = d.Ip;
        }

        if (conflict && (string.IsNullOrEmpty(ip) || ip == savedIp))
            return (savedIp, false, "原主机地址已由其他设备使用，请在电脑重新确认");
        if (string.IsNullOrEmpty(ip))
            return (savedIp, false, null);
        return (ip, true, null);
    }

    public static bool CheckConsoleMarker(string dir, DateTime nowUtc)
    {
        try
        {
            var data = Path.Combine(dir, "resources", "leishenSdk", "datacenter");
            var trait = new FileInfo(Path.Combine(data, "acc_trait.json"));
            if (!trait.Exists) return false;
            var age = nowUtc - trait.LastWriteTimeUtc;
            if (age < TimeSpan.Zero || age > TimeSpan.FromSeconds(45)) return false;

            var accing = new FileInfo(Path.Combine(data, "accing.txt"));
            if (!accing.Exists || accing.Length > 4096) return false;
            var text = File.ReadAllText(accing.FullName);
            return text.Contains("gateproxy.dll", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static List<ConflictItem> EvaluateConflicts(HostSignals h, LinkStatus link, bool running, bool lite)
    {
        var result = new List<ConflictItem>();
        void Add(string code, string reason, string advice, bool block)
        {
            result.Add(new ConflictItem
            {
                Code = code,
                Level = block && !lite ? "block" : "warn",
                Reason = reason,
                Advice = advice,
            });
        }

        if (h.Sdk && h.ActiveConsole)
            Add("console", "检测到雷神主机加速正在运行", "请先停止雷神的主机加速，恢复 Switch 配网后再启动网关。", true);

        if (h.OwnTun && !running && !lite)
            Add("wink", "WinkTun 已存在", "检查是否有其他实例正在运行。", true);

        if (!string.IsNullOrEmpty(h.Tunnel))
            Add("tunnel", "检测到活动隧道 " + h.Tunnel, "请检查其他软件的 TUN 设置。", h.Tunnel == link.OtherRoute && !running);

        if (h.Clients.Count > 0)
            Add("clients", "后台存在 " + string.Join("、", h.Clients), "应用运行本身不影响启动，请避免同时开启多个网关。", false);

        if (!lite)
        {
            if (h.DnsBusy)
                Add("dns", "电脑 53 端口无法独占", "已保留备用 DNS 路径，请按首页填写主机首选 DNS。", false);
            if (h.Ics)
                Add("ics", "Windows 共享服务正在运行", "如遇配网问题，请检查移动热点或网络共享。", false);
            if (!running && link.LanForwarding == true)
                Add("forwarding", "网卡转发原本已开启", "停止加速时将保留原状态。", false);
        }

        return result;
    }

    public static Exception? ProbeDnsBind(string ip)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && ip != "0.0.0.0")
        {
            var err = ProbeDnsAddress("0.0.0.0");
            if (err is not null) return err;
        }
        return ProbeDnsAddress(ip);
    }

    private static Exception? ProbeDnsAddress(string ip)
    {
        try
        {
            var addr = IPAddress.Parse(ip);
            using var udp = new UdpClient(new IPEndPoint(addr, 53));
            using var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            tcp.Bind(new IPEndPoint(addr, 53));
            tcp.Listen(1);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public static bool TryNormalizeMac(string? raw, out string normalized, out byte firstByte)
    {
        normalized = "";
        firstByte = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var hex = raw.Trim().Replace(":", "").Replace("-", "");
        if (hex.Length != 12) return false;
        try
        {
            var bytes = Convert.FromHexString(hex);
            firstByte = bytes[0];
            normalized = string.Join(':', bytes.Select(b => b.ToString("X2")));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseIPv4Bytes(string? s, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(s)) return false;
        if (!IPAddress.TryParse(s.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        bytes = ip.GetAddressBytes();
        return bytes.Length == 4;
    }
}

public sealed class FallbackGatewayManager : IGatewayManager
{
    public bool IsAdmin => false;
    public bool SupportsTun => false;
    public string Recover(string dataDir, string corePath) => "";

    public NetInfo InspectLan()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var props = nic.GetIPProperties();
            var gw = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
            foreach (var uni in props.UnicastAddresses)
            {
                if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null) continue;
                var ip = uni.Address.ToString();
                var mask = uni.IPv4Mask.ToString();
                var mac = string.Join(':', nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                return new NetInfo
                {
                    InterfaceName = nic.Name,
                    InterfaceIndex = props.GetIPv4Properties()?.Index ?? 1,
                    PcIp = ip,
                    SubnetMask = mask,
                    RouterGateway = gw,
                    Mac = mac,
                    SuggestedNsIp = GatewayHelpers.SuggestSwitchIp(ip, mask, gw),
                    IsAdmin = false,
                    Platform = RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin" : "linux",
                };
            }
        }
        return new NetInfo { Platform = "other" };
    }

    public LinkStatus InspectLink(NetInfo info, bool checkTun) => new()
    {
        LanReady = !string.IsNullOrEmpty(info.PcIp),
        AddressValid = GatewayHelpers.ValidSwitchIp(info.SuggestedNsIp, info),
    };

    public HostSignals InspectHost(NetInfo info, bool running) => new();
    public List<LanDevice> GetDevices(NetInfo info, string selectedIp, string rememberedMac) => [];
    public void PrepareBeforeStart(int interfaceIndex, int httpPort) { }
    public Task EnableTunForwardingAsync(Func<bool> isAlive, CancellationToken ct = default) => Task.CompletedTask;
    public void Cleanup() { }
    public Task<(int Missing, Exception? Error)> CheckFirewallAsync(int webPort, int proxyPort, bool lite, bool dnsEnabled, bool repair, CancellationToken ct = default) => Task.FromResult((0, (Exception?)null));
    public bool IsAutoStartEnabled() => false;
    public void SetAutoStart(bool enabled) => throw new InvalidOperationException("非 Windows 平台不支持开机自启");
    public void RepairLogonLimit() { }
    public void RelaunchAsAdmin(string extraArgs) => throw new InvalidOperationException("非 Windows 平台不支持提权");
    public void PowerControl(string action) => throw new InvalidOperationException("非 Windows 平台不支持电源控制");
    public bool SafeToSleep() => false;
    public Exception? ProbeDnsBind(string ip) => GatewayHelpers.ProbeDnsBind(ip);
}

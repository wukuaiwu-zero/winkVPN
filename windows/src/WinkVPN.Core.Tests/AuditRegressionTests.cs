using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using WinkVPN.Core.Config;
using WinkVPN.Core.Models;
using WinkVPN.Core.Runner;
using WinkVPN.Core.Server;
using WinkVPN.Core.Storage;
using WinkVPN.Core.Stun;
using WinkVPN.Core.Sub;
using WinkVPN.Windows.Platform;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void SubParser_HandlesDuplicateChain_ReservedTags_UrlSafeBase64_AndHysteria2Bandwidth()
    {
        var yaml = """
proxies:
  - name: "proxy"
    type: trojan
    server: s1.example.com
    port: 443
    password: secret
  - name: "JP"
    type: hysteria2
    server: s2.example.com
    port: 443
    auth: hy-secret
    up: "50 Mbps"
    down: "200 Mbps"
    obfs: salamander
    obfs-password: obfs-pw
  - name: "JP"
    type: trojan
    server: s3.example.com
    port: 443
    password: p3
  - name: "JP #2"
    type: trojan
    server: s4.example.com
    port: 443
    password: p4
  - name: "bad-socks"
    type: socks5
    server: s5.example.com
    port: 1080
    tls: true
""";
        // Encode as URL-safe Base64 without padding
        var b64Url = Convert.ToBase64String(Encoding.UTF8.GetBytes(yaml))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var nodes = SubParser.ParseClashYaml(Encoding.UTF8.GetBytes(b64Url));

        Assert.Equal(4, nodes.Count); // bad-socks (tls: true) skipped
        Assert.Equal("proxy-node", nodes[0].Tag); // reserved tag renamed
        Assert.Equal("JP", nodes[1].Tag);
        Assert.Equal("JP #2", nodes[2].Tag);
        Assert.Equal("JP #2 #2", nodes[3].Tag); // no tag collision
        Assert.Equal(4, nodes.Select(n => n.Tag).Distinct(StringComparer.Ordinal).Count());

        var hy = nodes[1].Outbound!;
        Assert.Equal("hysteria2", hy["type"]!.GetValue<string>());
        Assert.Equal("hy-secret", hy["password"]!.GetValue<string>());
        Assert.Equal(50, hy["up_mbps"]!.GetValue<int>());
        Assert.Equal(200, hy["down_mbps"]!.GetValue<int>());
    }

    [Fact]
    public void StunPacket_RejectsInvalidMagicCookie_AndSupportsIPv6Wrap()
    {
        var txId = new byte[12] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
        var badPkt = new byte[20];
        badPkt[0] = 0x01;
        badPkt[1] = 0x01; // BindingResponse
        badPkt[4] = 0xDE; // wrong magic cookie
        txId.CopyTo(badPkt, 8);

        Assert.False(StunPacket.TryParseBindingResponse(badPkt, txId, out _));

        var wrappedV6 = StunProber.WrapSocks5Udp("2001:db8::1", 3478, [0xAA, 0xBB]);
        Assert.Equal(0x04, wrappedV6[3]); // ATYP IPv6
        Assert.Equal(24, wrappedV6.Length);
        Assert.True(StunProber.TryUnwrapSocks5Udp(wrappedV6, out var payload));
        Assert.Equal(new byte[] { 0xAA, 0xBB }, payload.ToArray());
    }

    [Fact]
    public void SettingsStore_RecoversCorruptJson_AndCoalescesNullStrings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wink-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ invalid json !!!");
            var store = new SettingsStore(dir);
            Assert.True(File.Exists(Path.Combine(dir, "settings.json.corrupt")));
            Assert.Equal(WinkModes.ConsoleOnly, store.GetSnapshot().Settings.Mode);

            // Explicit JSON nulls must normalize to non-null empty strings in GetSnapshot()
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"mode":"console_only","game":null,"download_tag":null,"custom_switch_ip":null}""");
            var store2 = new SettingsStore(dir);
            var s = store2.GetSnapshot().Settings;
            Assert.Equal("", s.Game);
            Assert.Equal("", s.DownloadTag);
            Assert.Equal("", s.CustomSwitchIp);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void QuietConsole_AllowsWarnHttpHealth_AndRejectsBadOrUdpWarn()
    {
        var now = DateTimeOffset.UtcNow;
        var nowMs = now.ToUnixTimeMilliseconds();
        var stats = new ConsoleStats
        {
            Seen = true,
            Active = 0,
            LastUdp = 0,
            History = [new TrafficSample { At = nowMs - 500, Down = 0, Up = 0 }],
        };

        var httpWarn = new HealthSnapshot
        {
            Source = "http",
            State = "warn", // >= 170ms HTTP delay
            History = [new HealthPoint { At = nowMs - 2000, RttMs = 210, Ok = true }],
        };
        Assert.True(WinkController.QuietConsole(now, stats, httpWarn));

        var httpBad = new HealthSnapshot
        {
            Source = "http",
            State = "bad",
            History = [new HealthPoint { At = nowMs - 2000, RttMs = 0, Ok = false }],
        };
        Assert.False(WinkController.QuietConsole(now, stats, httpBad));

        var stunWarn = new HealthSnapshot
        {
            Source = "stun",
            State = "warn",
            History = [new HealthPoint { At = nowMs - 2000, RttMs = 210, Ok = true }],
        };
        Assert.False(WinkController.QuietConsole(now, stats, stunWarn));
    }

    [Fact]
    public void GatewayConfigBuilder_GlobalRuleStrictAndSplit_TrimsConsoleIp()
    {
        var node1 = new ProxyNode
        {
            Tag = "JP-01", Type = "trojan", SupportsUdp = true,
            Outbound = new JsonObject { ["type"] = "trojan", ["tag"] = "JP-01", ["server"] = "1.2.3.4", ["server_port"] = 443 },
        };
        var node2 = new ProxyNode
        {
            Tag = "HK-DL", Type = "trojan", SupportsUdp = false,
            Outbound = new JsonObject { ["type"] = "trojan", ["tag"] = "HK-DL", ["server"] = "5.6.7.8", ["server_port"] = 443 },
        };

        var bytes = GatewayConfigBuilder.BuildGatewayConfig(new GatewayOptions
        {
            Nodes = [node1, node2],
            SelectedTag = "JP-01",
            DownloadTag = "HK-DL",
            SplitDownload = true,
            Mode = WinkModes.GlobalRule,
            ScenePreset = "balanced",
            EnableTun = true,
            ConsoleIp = "  192.168.1.210  ",
            LanIp = "192.168.1.10",
            ProxyPort = 17891,
            ClashApiPort = 19090,
        });

        var doc = JsonNode.Parse(bytes)!.AsObject();
        var rules = doc["route"]!["rules"]!.AsArray();
        Assert.Contains(rules, r => r!["source_ip_cidr"]?.AsArray().Any(x => x!.GetValue<string>() == "192.168.1.210/32") == true);
        Assert.DoesNotContain(rules, r => r!["source_ip_cidr"]?.AsArray().Any(x => x!.GetValue<string>().Contains(' ')) == true);
    }

    [Fact]
    public async Task LocalApiServer_MobilePageHasNoInnerHtmlXss_AndRemoteCannotModifyConsoleIp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wink-sec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SettingsStore(dir);
            store.Update(s =>
            {
                s.Nodes =
                [
                    new ProxyNode
                    {
                        Tag = "<img src=x onerror=alert(1)>",
                        Type = "trojan",
                        SupportsUdp = true,
                        Region = "日本",
                        Outbound = new JsonObject { ["type"] = "trojan", ["server"] = "jp.example", ["server_port"] = 443 },
                    },
                ];
                s.SelectedTag = "<img src=x onerror=alert(1)>";
            });

            var runner = new SingBoxRunner("", dir);
            var ctrl = new WinkController(store, runner, new WinkVPN.Core.Gateway.FallbackGatewayManager());

            // Non-local remote settings update must reject custom_switch_ip modification with 403
            var ex = await Assert.ThrowsAsync<WinkApiException>(() =>
                ctrl.UpdateSettingsAsync(new SettingsUpdateRequest { HasCustomSwitchIp = true, CustomSwitchIp = "192.168.1.222" }, isLocal: false));
            Assert.Equal(403, ex.StatusCode);

            // Mobile remote page must use DOM textContent instead of innerHTML and use stop-and-sleep
            await using var api = await LocalApiServer.StartAsync(ctrl, IPAddress.Loopback, 0);
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{api.ListeningPort}") };
            var html = await http.GetStringAsync("/");
            Assert.DoesNotContain("innerHTML", html);
            Assert.Contains("createElement('option')", html);
            Assert.Contains("stop-and-sleep", html);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Win32StructLayouts_MatchOfficialWindowsX64Abi()
    {
        Assert.Equal(56, Marshal.SizeOf<NativeMethods.MIB_IPFORWARDROW>());
        Assert.Equal(28, Marshal.SizeOf<NativeMethods.SOCKADDR_INET>());
        Assert.Equal(32, Marshal.SizeOf<NativeMethods.IP_ADDRESS_PREFIX>());
        Assert.Equal(104, Marshal.SizeOf<NativeMethods.MIB_IPFORWARD_ROW2>());
        Assert.Equal(88, Marshal.SizeOf<NativeMethods.MIB_IPNET_ROW2>());
        Assert.Equal(168, Marshal.SizeOf<NativeMethods.MIB_IPINTERFACE_ROW>());
        Assert.Equal(64, Marshal.SizeOf<NativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION>());
        Assert.Equal(48, Marshal.SizeOf<NativeMethods.IO_COUNTERS>());
        Assert.Equal(144, Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
        Assert.Equal(8, Marshal.SizeOf<NativeMethods.LASTINPUTINFO>());
        Assert.Equal(28, Marshal.SizeOf<NativeMethods.SERVICE_STATUS>());

        Assert.Equal(41, (int)Marshal.OffsetOf<NativeMethods.MIB_IPINTERFACE_ROW>(nameof(NativeMethods.MIB_IPINTERFACE_ROW.ForwardingEnabled)));
        Assert.Equal(144, (int)Marshal.OffsetOf<NativeMethods.MIB_IPINTERFACE_ROW>(nameof(NativeMethods.MIB_IPINTERFACE_ROW.SitePrefixLength)));
        Assert.Equal(44, (int)Marshal.OffsetOf<NativeMethods.MIB_IPFORWARD_ROW2>(nameof(NativeMethods.MIB_IPFORWARD_ROW2.NextHop)));
        Assert.Equal(88, (int)Marshal.OffsetOf<NativeMethods.MIB_IPFORWARD_ROW2>(nameof(NativeMethods.MIB_IPFORWARD_ROW2.Protocol)));
        Assert.Equal(72, (int)Marshal.OffsetOf<NativeMethods.MIB_IPNET_ROW2>(nameof(NativeMethods.MIB_IPNET_ROW2.PhysicalAddressLength)));
        Assert.Equal(76, (int)Marshal.OffsetOf<NativeMethods.MIB_IPNET_ROW2>(nameof(NativeMethods.MIB_IPNET_ROW2.State)));
    }
}

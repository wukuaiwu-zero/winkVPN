using System.Text.Json.Nodes;
using WinkVPN.Core.Config;
using WinkVPN.Core.Models;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class GatewayConfigBuilderTests
{
    private static List<ProxyNode> SampleNodes() =>
    [
        new ProxyNode
        {
            Tag = "JP-UDP", Type = "hysteria2", SupportsUdp = true, Category = "gaming", Region = "日本",
            Outbound = new JsonObject { ["type"] = "hysteria2", ["server"] = "jp.test", ["server_port"] = 443, ["password"] = "x" },
        },
        new ProxyNode
        {
            Tag = "HK-DL", Type = "trojan", SupportsUdp = true, Category = "gaming", Region = "香港",
            Outbound = new JsonObject { ["type"] = "trojan", ["server"] = "hk.test", ["server_port"] = 443, ["password"] = "y" },
        },
    ];

    [Fact]
    public void BuildGatewayConfig_ConsoleOnlyWithSplitDownload_BuildsExpectedRules()
    {
        var bytes = GatewayConfigBuilder.BuildGatewayConfig(new GatewayOptions
        {
            Nodes = SampleNodes(),
            SelectedTag = "JP-UDP",
            DownloadTag = "HK-DL",
            SplitDownload = true,
            ScenePreset = "eshop_fast",
            Mode = WinkModes.ConsoleOnly,
            ConsoleIp = "192.168.1.210",
            LanIp = "192.168.1.10",
            LanInterface = "Ethernet",
            EnableTun = true,
            EnableDns = true,
            DnsListen = "192.168.1.10",
        });

        var doc = JsonNode.Parse(bytes)!.AsObject();
        Assert.True(doc["dns"]!["reverse_mapping"]!.GetValue<bool>());
        Assert.Equal("192.168.1.10", doc["dns"]!["servers"]![1]!["inet4_bind_address"]!.GetValue<string>());

        var outbounds = doc["outbounds"]!.AsArray();
        Assert.Contains(outbounds, o => o!["tag"]?.GetValue<string>() == "download_proxy" && o["default"]?.GetValue<string>() == "HK-DL");

        var rules = doc["route"]!["rules"]!.AsArray();
        Assert.Contains(rules, r => r!["outbound"]?.GetValue<string>() == "download_proxy"
            && r["domain"]!.AsArray().Any(d => d!.GetValue<string>() == "bvc-hac-lp1.cdn.nintendo.net"));
        Assert.Equal("Ethernet", doc["route"]!["default_interface"]!.GetValue<string>());
    }

    [Fact]
    public void BuildGatewayConfig_DownloadProxy_RejectsNonConsoleAndPrivate()
    {
        var bytes = GatewayConfigBuilder.BuildGatewayConfig(new GatewayOptions
        {
            Nodes = SampleNodes(),
            SelectedTag = "HK-DL",
            Mode = WinkModes.DownloadProxy,
            ConsoleIp = "192.168.1.210",
            LanIp = "192.168.1.10",
            ProxyPort = 17891,
        });

        var doc = JsonNode.Parse(bytes)!.AsObject();
        var inbound = doc["inbounds"]![0]!.AsObject();
        Assert.Equal("http", inbound["type"]!.GetValue<string>());
        Assert.Equal("192.168.1.10", inbound["listen"]!.GetValue<string>());
        Assert.Equal(17891, inbound["listen_port"]!.GetValue<int>());

        var rules = doc["route"]!["rules"]!.AsArray();
        Assert.Equal("reject", rules[0]!["action"]!.GetValue<string>());
        Assert.Equal("192.168.1.210/32", rules[0]!["source_ip_cidr"]![0]!.GetValue<string>());
    }

    [Fact]
    public void BuildProxyConfig_ProbeOnly_OmitsInbounds()
    {
        var bytes = GatewayConfigBuilder.BuildProxyConfig(new ProxyOptions
        {
            Nodes = SampleNodes(),
            SelectedTag = "JP-UDP",
            ClashApiPort = 19999,
            ProbeOnly = true,
        });

        var doc = JsonNode.Parse(bytes)!.AsObject();
        Assert.Null(doc["inbounds"]);
        Assert.Equal("127.0.0.1:19999", doc["experimental"]!["clash_api"]!["external_controller"]!.GetValue<string>());
    }
}

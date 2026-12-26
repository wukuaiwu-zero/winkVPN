using System.Text;
using WinkVPN.Core.Sub;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class SubParserTests
{
    [Fact]
    public void ParseSingBoxJson_FiltersControlOutbounds_AndDetectsRegionAndUdp()
    {
        var json = """
        {
          "outbounds": [
            { "type": "selector", "tag": "proxy", "outbounds": ["🇯🇵 东京 01"] },
            { "type": "direct", "tag": "direct" },
            { "type": "hysteria2", "tag": "🇯🇵 东京 01", "server": "jp.example.com", "server_port": 443, "password": "secret" },
            { "type": "http", "tag": "🇭🇰 香港 HTTP [CM]", "server": "hk.example.com", "server_port": 8080 },
            { "type": "socks5", "tag": "🇯🇵 东京 01", "server": "jp2.example.com", "server_port": 1080 }
          ]
        }
        """;

        var nodes = SubParser.ParseSingBoxJson(Encoding.UTF8.GetBytes(json));
        Assert.Equal(3, nodes.Count);

        Assert.Equal("🇯🇵 东京 01", nodes[0].Tag);
        Assert.True(nodes[0].SupportsUdp);
        Assert.Equal("gaming", nodes[0].Category);
        Assert.Equal("日本", nodes[0].Region);

        Assert.Equal("🇭🇰 香港 HTTP [CM]", nodes[1].Tag);
        Assert.False(nodes[1].SupportsUdp);
        Assert.Equal("download", nodes[1].Category);
        Assert.Equal("香港", nodes[1].Region);
        Assert.Contains("移动优化", nodes[1].Tags!);

        Assert.Equal("🇯🇵 东京 01 #2", nodes[2].Tag);
        Assert.Equal("socks", nodes[2].Type);
        Assert.Equal("5", nodes[2].Outbound!["version"]?.GetValue<string>());
    }

    [Fact]
    public void ParseClashYaml_SupportsProtocolsAndBase64()
    {
        var yaml = """
        proxies:
          - name: 新加坡 TUIC
            type: tuic
            server: sg.example.com
            port: 8443
            uuid: 11111111-1111-1111-1111-111111111111
            password: pass
            sni: sg.example.com
            congestion-controller: bbr
            udp-relay-mode: native
          - name: 台湾 VLESS Reality
            type: vless
            server: tw.example.com
            port: 443
            uuid: 22222222-2222-2222-2222-222222222222
            tls: true
            servername: www.apple.com
            client-fingerprint: chrome
            reality-opts:
              public-key: pubkey123
              short-id: abcd
          - name: 美国 SS 仅TCP
            type: ss
            server: us.example.com
            port: 8388
            cipher: aes-256-gcm
            password: pw
            udp: false
        """;

        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(yaml));
        var nodes = SubParser.ParseClashYaml(Encoding.UTF8.GetBytes(b64));

        Assert.Equal(3, nodes.Count);
        Assert.Equal("新加坡", nodes[0].Region);
        Assert.Equal("tuic", nodes[0].Type);
        Assert.True(nodes[0].SupportsUdp);
        Assert.Equal("bbr", nodes[0].Outbound!["congestion_control"]?.GetValue<string>());

        Assert.Equal("台湾", nodes[1].Region);
        Assert.Equal("pubkey123", nodes[1].Outbound!["tls"]!["reality"]!["public_key"]?.GetValue<string>());

        Assert.Equal("美国", nodes[2].Region);
        Assert.False(nodes[2].SupportsUdp);
        Assert.Equal("download", nodes[2].Category);
    }
}

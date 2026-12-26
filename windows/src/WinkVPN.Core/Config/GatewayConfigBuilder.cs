using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Config;

public sealed class GatewayOptions
{
    public bool SplitDownload { get; set; }
    public string DownloadTag { get; set; } = "";
    public string ScenePreset { get; set; } = "";
    public string ConsoleIp { get; set; } = "";
    public List<ProxyNode> Nodes { get; set; } = [];
    public string SelectedTag { get; set; } = "";
    public string Mode { get; set; } = WinkModes.ConsoleOnly;
    public int ProxyPort { get; set; } = 17891;
    public int ClashApiPort { get; set; } = 19090;
    public bool EnableDns { get; set; }
    public string DnsListen { get; set; } = "";
    public bool EnableTun { get; set; }
    public string LanInterface { get; set; } = "";
    public string LanIp { get; set; } = "";
    public string LogLevel { get; set; } = "info";
}

public sealed class ProxyOptions
{
    public List<ProxyNode> Nodes { get; set; } = [];
    public string SelectedTag { get; set; } = "";
    public int ProxyPort { get; set; } = 17891;
    public int ClashApiPort { get; set; } = 19090;
    public string LogLevel { get; set; } = "info";
    public bool ProbeOnly { get; set; }
}

public static class GatewayConfigBuilder
{
    private static readonly string[] DomesticDomainSuffixes =
    [
        ".cn", ".qq.com", ".wechat.com", ".weixin.qq.com", ".alicdn.com", ".aliyun.com",
        ".taobao.com", ".tmall.com", ".jd.com", ".baidu.com", ".bdstatic.com", ".163.com",
        ".126.net", ".bilibili.com", ".hdslb.com", ".mi.com", ".xiaomi.com", ".bytedance.com",
        ".douyin.com", ".zhihu.com",
    ];

    public static byte[] BuildGatewayConfig(GatewayOptions opts)
    {
        if (opts.Nodes.Count == 0)
            throw new InvalidOperationException("节点列表为空，请先更新订阅");

        var proxyPort = opts.ProxyPort > 0 ? opts.ProxyPort : 17891;
        var clashApiPort = opts.ClashApiPort > 0 ? opts.ClashApiPort : 19090;
        var mode = string.IsNullOrEmpty(opts.Mode) ? WinkModes.ConsoleOnly : opts.Mode;
        var logLevel = string.IsNullOrEmpty(opts.LogLevel) ? "info" : opts.LogLevel;

        var (outbounds, tags, selectorDefault) = BuildOutbounds(opts.Nodes, opts.SelectedTag);
        if (string.IsNullOrEmpty(selectorDefault))
            throw new InvalidOperationException("未找到有效节点");

        if (mode == WinkModes.DownloadProxy)
            return BuildDownloadConfig(opts, proxyPort, clashApiPort, logLevel, outbounds);

        var inbounds = new JsonArray();
        var localDns = new JsonObject
        {
            ["tag"] = "dns_local",
            ["type"] = "udp",
            ["server"] = "223.5.5.5",
        };

        if (opts.EnableTun)
        {
            if (!string.IsNullOrEmpty(opts.LanIp))
            {
                if (!TryParseIPv4(opts.LanIp, out var lanIp))
                    throw new InvalidOperationException("未获取到有效的局域网 IPv4 地址");

                var lanStr = lanIp.ToString();
                localDns["inet4_bind_address"] = lanStr;
                foreach (var node in outbounds)
                {
                    if (node is not JsonObject ob) continue;
                    if (ob["type"]?.GetValue<string>() == "selector"
                        || ob["detour"] is not null
                        || ob["network_strategy"] is not null
                        || ob["bind_interface"] is not null
                        || ob["inet4_bind_address"] is not null)
                        continue;
                    ob["inet4_bind_address"] = lanStr;
                }
            }

            var excluded = new JsonArray(
                "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
                "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/4", "255.255.255.255/32");

            var tun = new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "WinkTun",
                ["address"] = new JsonArray("172.19.0.1/30"),
                ["mtu"] = 1400,
                ["auto_route"] = true,
                ["strict_route"] = false,
                ["stack"] = "gvisor",
                ["route_exclude_address"] = excluded,
            };

            if (mode == WinkModes.ConsoleOnly)
            {
                tun["dns_mode"] = "disabled";
                excluded.Add("223.5.5.5/32");
                excluded.Add("119.29.29.29/32");
            }
            inbounds.Add(tun);
        }

        if (opts.EnableDns)
        {
            var dnsListen = string.IsNullOrWhiteSpace(opts.DnsListen) ? "0.0.0.0" : opts.DnsListen.Trim();
            inbounds.Add(new JsonObject
            {
                ["type"] = "direct",
                ["tag"] = "dns-in",
                ["listen"] = dnsListen,
                ["listen_port"] = 53,
            });
        }

        inbounds.Add(new JsonObject
        {
            ["type"] = "mixed",
            ["tag"] = "mixed-in",
            ["listen"] = "127.0.0.1",
            ["listen_port"] = proxyPort,
        });

        var routeRules = new JsonArray();
        if (mode == WinkModes.ConsoleOnly && opts.EnableTun)
        {
            if (!TryParseIPv4(opts.ConsoleIp, out var consoleIp))
                throw new InvalidOperationException("请先确认 Switch IPv4 地址");

            routeRules.Add(new JsonObject
            {
                ["type"] = "logical",
                ["mode"] = "and",
                ["rules"] = new JsonArray(
                    new JsonObject { ["inbound"] = "tun-in" },
                    new JsonObject
                    {
                        ["source_ip_cidr"] = new JsonArray($"{consoleIp}/32"),
                        ["invert"] = true,
                    }),
                ["outbound"] = "direct",
            });
        }

        if (opts.EnableTun)
        {
            routeRules.Add(new JsonObject
            {
                ["inbound"] = "tun-in",
                ["port"] = 53,
                ["action"] = "hijack-dns",
            });
        }

        if (opts.EnableDns)
        {
            routeRules.Add(new JsonObject
            {
                ["inbound"] = "dns-in",
                ["action"] = "hijack-dns",
            });
        }

        routeRules.Add(new JsonObject { ["action"] = "sniff" });
        routeRules.Add(new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" });
        routeRules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });

        var split = false;
        if (opts.EnableTun && opts.SplitDownload && !string.IsNullOrEmpty(opts.DownloadTag) && opts.ScenePreset != "global")
        {
            if (tags.Contains(opts.DownloadTag))
            {
                if (tags.Contains("download_proxy"))
                    throw new InvalidOperationException("节点名称 download_proxy 与下载分流器冲突，请重命名");
                if (!TryParseIPv4(opts.ConsoleIp, out var consoleIp))
                    throw new InvalidOperationException("下载分流需要有效主机 IP");

                split = true;
                var dlTags = new JsonArray();
                foreach (var t in tags) dlTags.Add(t);
                outbounds.Add(new JsonObject
                {
                    ["type"] = "selector",
                    ["tag"] = "download_proxy",
                    ["outbounds"] = dlTags,
                    ["default"] = opts.DownloadTag,
                });

                var domains = new JsonArray("atum.hac.lp1.d4c.nintendo.net", "atumn.hac.lp1.d4c.nintendo.net");
                if (opts.ScenePreset == "eshop_fast")
                {
                    domains.Add("bvc-hac-lp1.cdn.nintendo.net");
                    domains.Add("bcat-list-lp1.cdn.nintendo.net");
                }

                routeRules.Add(new JsonObject
                {
                    ["inbound"] = "tun-in",
                    ["network"] = "tcp",
                    ["source_ip_cidr"] = new JsonArray($"{consoleIp}/32"),
                    ["domain"] = domains,
                    ["outbound"] = "download_proxy",
                });
            }
        }

        if (mode == WinkModes.GlobalRule && opts.ScenePreset != "global")
        {
            if (opts.EnableTun && split && opts.ScenePreset != "p2p_strict")
            {
                var consoleIp = TryParseIPv4(opts.ConsoleIp, out var parsedIp) ? parsedIp.ToString() : opts.ConsoleIp.Trim();
                routeRules.Add(new JsonObject
                {
                    ["inbound"] = "tun-in",
                    ["network"] = "udp",
                    ["source_ip_cidr"] = new JsonArray($"{consoleIp}/32"),
                    ["outbound"] = "proxy",
                });
            }

            if (opts.EnableTun && opts.ScenePreset == "p2p_strict")
            {
                if (!TryParseIPv4(opts.ConsoleIp, out var consoleIp))
                    throw new InvalidOperationException("严格联机需要有效主机 IP");

                routeRules.Add(new JsonObject
                {
                    ["inbound"] = "tun-in",
                    ["source_ip_cidr"] = new JsonArray($"{consoleIp}/32"),
                    ["outbound"] = "proxy",
                });
            }

            routeRules.Add(new JsonObject
            {
                ["domain_suffix"] = ToJsonArray(DomesticDomainSuffixes),
                ["outbound"] = "direct",
            });
        }

        var route = new JsonObject
        {
            ["rules"] = routeRules,
            ["final"] = "proxy",
            ["default_domain_resolver"] = "dns_local",
        };
        if (opts.EnableTun && !string.IsNullOrEmpty(opts.LanInterface))
            route["default_interface"] = opts.LanInterface;
        else
            route["auto_detect_interface"] = true;

        var cfg = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = logLevel, ["timestamp"] = true },
            ["dns"] = new JsonObject
            {
                ["reverse_mapping"] = split,
                ["servers"] = new JsonArray(
                    new JsonObject
                    {
                        ["tag"] = "dns_remote",
                        ["type"] = "https",
                        ["server"] = "1.1.1.1",
                        ["detour"] = "proxy",
                    },
                    localDns),
                ["rules"] = new JsonArray(
                    new JsonObject
                    {
                        ["domain_suffix"] = ToJsonArray(DomesticDomainSuffixes),
                        ["server"] = "dns_local",
                    }),
                ["final"] = "dns_remote",
                ["strategy"] = "ipv4_only",
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["route"] = route,
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashApiPort}",
                },
            },
        };

        return Encoding.UTF8.GetBytes(cfg.ToJsonString(WinkJson.Indented));
    }

    private static byte[] BuildDownloadConfig(GatewayOptions opts, int proxyPort, int clashApiPort, string logLevel, JsonArray outbounds)
    {
        if (!TryParseIPv4(opts.LanIp, out var lan) || !TryParseIPv4(opts.ConsoleIp, out var console)
            || !IsPrivateIPv4(lan) || !IsPrivateIPv4(console) || lan.Equals(console))
            throw new InvalidOperationException("轻量下载需要电脑与主机使用不同的局域网 IPv4 地址");

        var cfg = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = logLevel, ["timestamp"] = true },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(new JsonObject { ["type"] = "local", ["tag"] = "system" }),
                ["strategy"] = "ipv4_only",
            },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "http",
                ["tag"] = "download-in",
                ["listen"] = lan.ToString(),
                ["listen_port"] = proxyPort,
            }),
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["default_domain_resolver"] = "system",
                ["rules"] = new JsonArray(
                    new JsonObject
                    {
                        ["source_ip_cidr"] = new JsonArray($"{console}/32"),
                        ["invert"] = true,
                        ["action"] = "reject",
                    },
                    new JsonObject
                    {
                        ["ip_is_private"] = true,
                        ["action"] = "reject",
                    }),
                ["final"] = "proxy",
            },
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashApiPort}",
                },
            },
        };

        return Encoding.UTF8.GetBytes(cfg.ToJsonString(WinkJson.Indented));
    }

    public static byte[] BuildProxyConfig(ProxyOptions opts)
    {
        if (opts.Nodes.Count == 0)
            throw new InvalidOperationException("节点列表为空，请先更新订阅");

        var proxyPort = opts.ProxyPort > 0 ? opts.ProxyPort : 17891;
        var clashApiPort = opts.ClashApiPort > 0 ? opts.ClashApiPort : 19090;
        var logLevel = string.IsNullOrEmpty(opts.LogLevel) ? "info" : opts.LogLevel;

        var (outbounds, _, selectorDefault) = BuildOutbounds(opts.Nodes, opts.SelectedTag);
        if (string.IsNullOrEmpty(selectorDefault))
            throw new InvalidOperationException("未找到有效节点");

        var cfg = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = logLevel, ["timestamp"] = true },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(
                    new JsonObject
                    {
                        ["tag"] = "dns_remote",
                        ["type"] = "https",
                        ["server"] = "1.1.1.1",
                        ["detour"] = "proxy",
                    },
                    new JsonObject
                    {
                        ["tag"] = "dns_local",
                        ["type"] = "udp",
                        ["server"] = "223.5.5.5",
                    }),
                ["rules"] = new JsonArray(
                    new JsonObject
                    {
                        ["domain_suffix"] = ToJsonArray(DomesticDomainSuffixes),
                        ["server"] = "dns_local",
                    }),
                ["final"] = "dns_remote",
                ["strategy"] = "ipv4_only",
            },
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["rules"] = new JsonArray(
                    new JsonObject { ["action"] = "sniff" },
                    new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" },
                    new JsonObject { ["domain_suffix"] = ToJsonArray(DomesticDomainSuffixes), ["outbound"] = "direct" }),
                ["final"] = "proxy",
                ["default_domain_resolver"] = "dns_local",
            },
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashApiPort}",
                },
            },
        };

        if (!opts.ProbeOnly)
        {
            cfg["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "0.0.0.0",
                ["listen_port"] = proxyPort,
            });
        }

        return Encoding.UTF8.GetBytes(cfg.ToJsonString(WinkJson.Indented));
    }

    private static (JsonArray Outbounds, List<string> Tags, string SelectedTag) BuildOutbounds(List<ProxyNode> nodes, string selectedTag)
    {
        var tags = new List<string>();
        var nodeOutbounds = new List<JsonObject>();
        var hasSelected = false;

        foreach (var n in nodes)
        {
            if (n.Outbound is null || string.IsNullOrEmpty(n.Tag)) continue;
            var ob = n.Outbound.DeepClone().AsObject();
            ob["tag"] = n.Tag;
            nodeOutbounds.Add(ob);
            tags.Add(n.Tag);
            if (n.Tag == selectedTag) hasSelected = true;
        }

        if (tags.Count == 0)
            return (new JsonArray(), [], "");

        if (!hasSelected)
            selectedTag = PickDefaultGamingTag(nodes, tags[0]);

        var outbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "selector",
                ["tag"] = "proxy",
                ["outbounds"] = ToJsonArray(tags),
                ["default"] = selectedTag,
            }
        };
        foreach (var ob in nodeOutbounds) outbounds.Add(ob);
        outbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });
        return (outbounds, tags, selectedTag);
    }

    private static string PickDefaultGamingTag(List<ProxyNode> nodes, string fallback)
    {
        foreach (var n in nodes)
        {
            if (n.Category == "gaming" && (n.Region == "日本" || n.Region == "香港"))
                return n.Tag;
        }
        foreach (var n in nodes)
        {
            if (n.SupportsUdp) return n.Tag;
        }
        return fallback;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> items)
    {
        var arr = new JsonArray();
        foreach (var item in items) arr.Add(item);
        return arr;
    }

    public static bool TryParseIPv4(string? text, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!IPAddress.TryParse(text.Trim(), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        address = ip;
        return true;
    }

    public static bool IsPrivateIPv4(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return false;
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }
}

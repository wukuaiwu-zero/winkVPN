package config

import (
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"strings"

	"winkvpn/core/sub"
)

const (
	ModeConsoleOnly = "console_only"
	ModeGlobalRule  = "global_rule"
	// This address must stay inside WinkTun even when PC resolvers bypass it.
	SwitchFallbackDNS = "8.8.8.8"
)

// GatewayOptions configures Windows LAN Gateway + TUN transparent proxy generation for sing-box v1.14.
type GatewayOptions struct {
	ConsoleIP    string
	Nodes        []sub.Node
	SelectedTag  string
	Mode         string // "console_only" (default) or "global_rule"
	ProxyPort    int    // mixed inbound port for local STUN test & HTTP fallback (default 17891)
	ClashAPIPort int    // Clash API port (default 19090)
	EnableDNS    bool   // bind direct DNS inbound on port 53 for Switch DNS hijack (default true)
	DNSListen    string // IP address to bind dns-in (defaults to "0.0.0.0" when empty)
	EnableTUN    bool   // enable WinkTun gvisor TUN inbound (default true)
	LANInterface string // physical uplink selected before installing TUN routes
	LANIP        string // physical IPv4 source for outbound sockets
	LogLevel     string // info, warn, error
}

// ProxyOptions configures lightweight standalone HTTP/SOCKS5 proxy (Android / dev testing).
type ProxyOptions struct {
	Nodes        []sub.Node
	SelectedTag  string
	ProxyPort    int
	ClashAPIPort int
	LogLevel     string
}

// BuildGatewayConfig builds a sing-box v1.14 configuration for Windows Switch LAN Gateway mode.
func BuildGatewayConfig(opts GatewayOptions) ([]byte, error) {
	if len(opts.Nodes) == 0 {
		return nil, errors.New("节点列表为空，请先更新订阅")
	}
	if opts.ProxyPort <= 0 {
		opts.ProxyPort = 17891
	}
	if opts.ClashAPIPort <= 0 {
		opts.ClashAPIPort = 19090
	}
	if opts.Mode == "" {
		opts.Mode = ModeConsoleOnly
	}
	if opts.LogLevel == "" {
		opts.LogLevel = "info"
	}

	outbounds, selectorDefault := buildOutbounds(opts.Nodes, opts.SelectedTag)
	if selectorDefault == "" {
		return nil, errors.New("未找到有效节点")
	}

	inbounds := make([]map[string]any, 0, 3)
	localDNS := map[string]any{"tag": "dns_local", "type": "udp", "server": "223.5.5.5"}
	if opts.EnableTUN {
		if opts.LANIP != "" {
			ip := net.ParseIP(opts.LANIP).To4()
			if ip == nil {
				return nil, errors.New("未获取到有效的局域网 IPv4 地址")
			}
			localDNS["inet4_bind_address"] = ip.String()
			for _, ob := range outbounds {
				if ob["type"] == "selector" || ob["detour"] != nil || ob["network_strategy"] != nil ||
					ob["bind_interface"] != nil || ob["inet4_bind_address"] != nil {
					continue
				}
				ob["inet4_bind_address"] = ip.String()
			}
		}
		tun := map[string]any{
			"type":           "tun",
			"tag":            "tun-in",
			"interface_name": "WinkTun",
			"address":        []string{"172.19.0.1/30"},
			"mtu":            1400,
			"auto_route":     true,
			"strict_route":   false,
			"stack":          "gvisor",
			"route_exclude_address": []string{
				"10.0.0.0/8",
				"100.64.0.0/10",
				"127.0.0.0/8",
				"169.254.0.0/16",
				"172.16.0.0/12",
				"192.168.0.0/16",
				"224.0.0.0/4",
				"255.255.255.255/32",
			},
		}
		if opts.Mode == ModeConsoleOnly {
			// Keep Windows on its original DNS. Switch DNS is routed explicitly below.
			tun["dns_mode"] = "disabled"
			// These bootstrap resolvers were repeatedly re-entering direct UDP
			// forwarding on Windows. Keep them on the physical route.
			excluded := tun["route_exclude_address"].([]string)
			tun["route_exclude_address"] = append(excluded, "223.5.5.5/32", "119.29.29.29/32")
		}
		inbounds = append(inbounds, tun)
	}
	if opts.EnableDNS {
		dnsListen := strings.TrimSpace(opts.DNSListen)
		if dnsListen == "" {
			dnsListen = "0.0.0.0"
		}
		inbounds = append(inbounds, map[string]any{
			"type":        "direct",
			"tag":         "dns-in",
			"listen":      dnsListen,
			"listen_port": 53,
		})
	}
	inbounds = append(inbounds, map[string]any{
		"type":        "mixed",
		"tag":         "mixed-in",
		"listen":      "127.0.0.1",
		"listen_port": opts.ProxyPort,
	})

	var routeRules []map[string]any
	if opts.Mode == ModeConsoleOnly && opts.EnableTUN {
		ip := net.ParseIP(opts.ConsoleIP).To4()
		if ip == nil {
			return nil, errors.New("请先确认 Switch IPv4 地址")
		}
		// Bypass other TUN sources before DNS interception. Local mixed-in is used for STUN.
		routeRules = append(routeRules, map[string]any{
			"type": "logical",
			"mode": "and",
			"rules": []map[string]any{
				{"inbound": "tun-in"},
				{"source_ip_cidr": []string{ip.String() + "/32"}, "invert": true},
			},
			"outbound": "direct",
		})
	}
	if opts.EnableTUN {
		routeRules = append(routeRules, map[string]any{
			"inbound": "tun-in", "port": 53, "action": "hijack-dns",
		})
	}
	if opts.EnableDNS {
		routeRules = append(routeRules, map[string]any{
			"inbound": "dns-in",
			"action":  "hijack-dns",
		})
	}
	routeRules = append(routeRules,
		map[string]any{"action": "sniff"},
		map[string]any{"protocol": "dns", "action": "hijack-dns"},
		map[string]any{"ip_is_private": true, "outbound": "direct"},
	)

	if opts.Mode == ModeGlobalRule {
		// Global rule mode: bypass obvious Chinese domestic domains, proxy the rest.
		routeRules = append(routeRules, map[string]any{
			"domain_suffix": domesticDomainSuffixes(),
			"outbound":      "direct",
		})
	}

	route := map[string]any{
		"rules": routeRules, "final": "proxy", "default_domain_resolver": "dns_local",
	}
	if opts.EnableTUN && opts.LANInterface != "" {
		route["default_interface"] = opts.LANInterface
	} else {
		route["auto_detect_interface"] = true
	}
	cfg := map[string]any{
		"log": map[string]any{
			"level":     opts.LogLevel,
			"timestamp": true,
		},
		"dns": map[string]any{
			"servers": []map[string]any{
				{
					"tag":    "dns_remote",
					"type":   "https",
					"server": "1.1.1.1",
					"detour": "proxy",
				},
				localDNS,
			},
			"rules": []map[string]any{
				{
					"domain_suffix": domesticDomainSuffixes(),
					"server":        "dns_local",
				},
			},
			"final":    "dns_remote",
			"strategy": "ipv4_only",
		},
		"inbounds":  inbounds,
		"outbounds": outbounds,
		"route":     route,
		"experimental": map[string]any{
			"clash_api": map[string]any{
				"external_controller": fmt.Sprintf("127.0.0.1:%d", opts.ClashAPIPort),
			},
		},
	}

	return json.MarshalIndent(cfg, "", "  ")
}

// BuildProxyConfig builds a sing-box v1.14 configuration for standalone HTTP/SOCKS5 proxy mode
// (used by Android No-PC eShop proxy and local verification).
func BuildProxyConfig(opts ProxyOptions) ([]byte, error) {
	if len(opts.Nodes) == 0 {
		return nil, errors.New("节点列表为空，请先更新订阅")
	}
	if opts.ProxyPort <= 0 {
		opts.ProxyPort = 17891
	}
	if opts.ClashAPIPort <= 0 {
		opts.ClashAPIPort = 19090
	}
	if opts.LogLevel == "" {
		opts.LogLevel = "info"
	}

	outbounds, selectorDefault := buildOutbounds(opts.Nodes, opts.SelectedTag)
	if selectorDefault == "" {
		return nil, errors.New("未找到有效节点")
	}

	cfg := map[string]any{
		"log": map[string]any{
			"level":     opts.LogLevel,
			"timestamp": true,
		},
		"dns": map[string]any{
			"servers": []map[string]any{
				{
					"tag":    "dns_remote",
					"type":   "https",
					"server": "1.1.1.1",
					"detour": "proxy",
				},
				{
					"tag":    "dns_local",
					"type":   "udp",
					"server": "223.5.5.5",
				},
			},
			"rules": []map[string]any{
				{
					"domain_suffix": domesticDomainSuffixes(),
					"server":        "dns_local",
				},
			},
			"final":    "dns_remote",
			"strategy": "ipv4_only",
		},
		"inbounds": []map[string]any{
			{
				"type":        "mixed",
				"tag":         "mixed-in",
				"listen":      "0.0.0.0",
				"listen_port": opts.ProxyPort,
			},
		},
		"outbounds": outbounds,
		"route": map[string]any{
			"rules": []map[string]any{
				{"action": "sniff"},
				{"ip_is_private": true, "outbound": "direct"},
				{"domain_suffix": domesticDomainSuffixes(), "outbound": "direct"},
			},
			"final":                   "proxy",
			"default_domain_resolver": "dns_local",
		},
		"experimental": map[string]any{
			"clash_api": map[string]any{
				"external_controller": fmt.Sprintf("127.0.0.1:%d", opts.ClashAPIPort),
			},
		},
	}

	return json.MarshalIndent(cfg, "", "  ")
}

func buildOutbounds(nodes []sub.Node, selectedTag string) ([]map[string]any, string) {
	tags := make([]string, 0, len(nodes))
	nodeOutbounds := make([]map[string]any, 0, len(nodes))
	hasSelected := false

	for _, n := range nodes {
		if n.Outbound == nil || n.Tag == "" {
			continue
		}
		ob := cloneMap(n.Outbound)
		ob["tag"] = n.Tag
		nodeOutbounds = append(nodeOutbounds, ob)
		tags = append(tags, n.Tag)
		if n.Tag == selectedTag {
			hasSelected = true
		}
	}

	if len(tags) == 0 {
		return nil, ""
	}
	if !hasSelected {
		selectedTag = pickDefaultGamingTag(nodes, tags[0])
	}

	outbounds := make([]map[string]any, 0, len(nodeOutbounds)+2)
	outbounds = append(outbounds, map[string]any{
		"type":      "selector",
		"tag":       "proxy",
		"outbounds": tags,
		"default":   selectedTag,
	})
	outbounds = append(outbounds, nodeOutbounds...)
	outbounds = append(outbounds, map[string]any{
		"type": "direct",
		"tag":  "direct",
	})
	return outbounds, selectedTag
}

func pickDefaultGamingTag(nodes []sub.Node, fallback string) string {
	for _, n := range nodes {
		if n.Category == "gaming" && (n.Region == "日本" || n.Region == "香港") {
			return n.Tag
		}
	}
	for _, n := range nodes {
		if n.SupportsUDP {
			return n.Tag
		}
	}
	return fallback
}

func cloneMap(src map[string]any) map[string]any {
	dst := make(map[string]any, len(src))
	for k, v := range src {
		dst[k] = v
	}
	return dst
}

func domesticDomainSuffixes() []string {
	return []string{
		".cn",
		".qq.com",
		".wechat.com",
		".weixin.qq.com",
		".alicdn.com",
		".aliyun.com",
		".taobao.com",
		".tmall.com",
		".jd.com",
		".baidu.com",
		".bdstatic.com",
		".163.com",
		".126.net",
		".bilibili.com",
		".hdslb.com",
		".mi.com",
		".xiaomi.com",
		".bytedance.com",
		".douyin.com",
		".zhihu.com",
	}
}

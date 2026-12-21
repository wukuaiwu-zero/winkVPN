package config

import (
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"slices"
	"testing"

	"winkvpn/core/sub"
)

func sampleNodes() []sub.Node {
	raw := []byte(`{
		"outbounds": [
			{
				"type": "tuic",
				"tag": "🇯🇵 日本5",
				"server": "jp5.example.com",
				"server_port": 443,
				"uuid": "11111111-1111-1111-1111-111111111111",
				"password": "secret",
				"congestion_control": "bbr",
				"udp_relay_mode": "native",
				"tls": {"enabled": true, "server_name": "jp5.example.com", "alpn": ["h3"], "insecure": true}
			},
			{
				"type": "hysteria2",
				"tag": "🇭🇰 香港03",
				"server": "hk3.example.com",
				"server_port": 443,
				"password": "secret",
				"tls": {"enabled": true, "server_name": "hk3.example.com", "alpn": ["h3"], "insecure": true}
			},
			{
				"type": "vless",
				"tag": "🇭🇰 香港02",
				"server": "hk2.example.com",
				"server_port": 443,
				"uuid": "11111111-1111-1111-1111-111111111111",
				"tls": {
					"enabled": true,
					"server_name": "hk2.example.com",
					"utls": {"enabled": true, "fingerprint": "chrome"},
					"reality": {"enabled": true, "public_key": "c9DdggKaJGSH7FN3JgGbi9ZvsUqOGGpIr7BhzTWeTCo"}
				}
			},
			{
				"type": "http",
				"tag": "🇯🇵 日本[CM]",
				"server": "jpcm.example.com",
				"server_port": 443,
				"username": "u",
				"password": "p",
				"tls": {"enabled": true, "server_name": "jpcm.example.com"}
			}
		]
	}`)
	nodes, err := sub.ParseSingBoxJSON(raw)
	if err != nil {
		panic(err)
	}
	return nodes
}

func TestBuildGatewayConfig(t *testing.T) {
	data, err := BuildGatewayConfig(GatewayOptions{
		ConsoleIP:    "192.168.1.210",
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    true,
		DNSListen:    "192.168.1.10",
		EnableTUN:    true,
	})
	if err != nil {
		t.Fatalf("BuildGatewayConfig failed: %v", err)
	}

	var parsed map[string]any
	if err := json.Unmarshal(data, &parsed); err != nil {
		t.Fatalf("invalid json: %v", err)
	}
	if parsed["route"] == nil || parsed["dns"] == nil || parsed["inbounds"] == nil {
		t.Fatalf("missing top-level sections")
	}

	inbounds := parsed["inbounds"].([]any)
	var foundDNS bool
	for _, rawIn := range inbounds {
		in := rawIn.(map[string]any)
		if in["tag"] == "dns-in" {
			foundDNS = true
			if in["listen"] != "192.168.1.10" {
				t.Fatalf("expected dns-in listen 192.168.1.10, got %v", in["listen"])
			}
			if int(in["listen_port"].(float64)) != 53 {
				t.Fatalf("expected dns-in listen_port 53, got %v", in["listen_port"])
			}
		}
	}
	if !foundDNS {
		t.Fatalf("expected dns-in inbound when EnableDNS=true")
	}

	route := parsed["route"].(map[string]any)
	rules := route["rules"].([]any)
	var foundDNSInboundRule bool
	for _, rawRule := range rules {
		rule := rawRule.(map[string]any)
		if rule["inbound"] == "dns-in" && rule["action"] == "hijack-dns" {
			foundDNSInboundRule = true
		}
	}
	if !foundDNSInboundRule {
		t.Fatalf("expected hijack-dns rule for dns-in")
	}

	// Verify EnableDNS=false omits dns-in while retaining protocol dns hijack rule.
	dataNoDNS, err := BuildGatewayConfig(GatewayOptions{
		ConsoleIP:    "192.168.1.210",
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    false,
		EnableTUN:    true,
	})
	if err != nil {
		t.Fatalf("BuildGatewayConfig (no DNS) failed: %v", err)
	}
	var parsedNoDNS map[string]any
	if err := json.Unmarshal(dataNoDNS, &parsedNoDNS); err != nil {
		t.Fatalf("invalid json: %v", err)
	}
	for _, rawIn := range parsedNoDNS["inbounds"].([]any) {
		if rawIn.(map[string]any)["tag"] == "dns-in" {
			t.Fatalf("did not expect dns-in inbound when EnableDNS=false")
		}
	}
	var foundProtoDNSHijack bool
	for _, rawRule := range parsedNoDNS["route"].(map[string]any)["rules"].([]any) {
		rule := rawRule.(map[string]any)
		if rule["protocol"] == "dns" && rule["action"] == "hijack-dns" {
			foundProtoDNSHijack = true
		}
	}
	if !foundProtoDNSHijack {
		t.Fatalf("expected protocol dns hijack-dns rule when EnableDNS=false")
	}
}

func TestBuildProxyConfig(t *testing.T) {
	data, err := BuildProxyConfig(ProxyOptions{
		Nodes:        sampleNodes(),
		SelectedTag:  "🇭🇰 香港03",
		ProxyPort:    17891,
		ClashAPIPort: 19090,
	})
	if err != nil {
		t.Fatalf("BuildProxyConfig failed: %v", err)
	}

	var parsed map[string]any
	if err := json.Unmarshal(data, &parsed); err != nil {
		t.Fatalf("invalid json: %v", err)
	}
	inbounds := parsed["inbounds"].([]any)
	if len(inbounds) != 1 {
		t.Fatalf("expected 1 inbound in proxy config, got %d", len(inbounds))
	}
}

func TestSingBoxCheckSchema(t *testing.T) {
	sbPath := filepath.Join("..", "..", ".build-cache", "sing-box")
	if runtime.GOOS == "windows" {
		sbPath += ".exe"
	}
	if _, err := os.Stat(sbPath); err != nil {
		t.Skip("sing-box binary not in .build-cache, skipping schema check")
	}

	tmpDir := t.TempDir()
	gw, err := BuildGatewayConfig(GatewayOptions{
		ConsoleIP:    "192.168.1.210",
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    true,
		DNSListen:    "192.168.1.10",
		EnableTUN:    true,
	})
	if err != nil {
		t.Fatalf("BuildGatewayConfig failed: %v", err)
	}
	gwFile := filepath.Join(tmpDir, "gateway.json")
	if err := os.WriteFile(gwFile, gw, 0o644); err != nil {
		t.Fatal(err)
	}
	if out, err := exec.Command(sbPath, "check", "-c", gwFile).CombinedOutput(); err != nil {
		t.Fatalf("sing-box check gateway.json failed: %v\n%s", err, string(out))
	}

	gwNoDNS, err := BuildGatewayConfig(GatewayOptions{
		LANIP:        "192.168.1.10",
		LANInterface: "以太网",
		ConsoleIP:    "192.168.1.210",
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    false,
		EnableTUN:    true,
	})
	if err != nil {
		t.Fatalf("BuildGatewayConfig (no DNS) failed: %v", err)
	}
	gwNoDNSFile := filepath.Join(tmpDir, "gateway-nodns.json")
	if err := os.WriteFile(gwNoDNSFile, gwNoDNS, 0o644); err != nil {
		t.Fatal(err)
	}
	if out, err := exec.Command(sbPath, "check", "-c", gwNoDNSFile).CombinedOutput(); err != nil {
		t.Fatalf("sing-box check gateway-nodns.json failed: %v\n%s", err, string(out))
	}

	download, err := BuildGatewayConfig(GatewayOptions{
		Nodes: sampleNodes(), Mode: ModeDownload, ConsoleIP: "192.168.1.210", LANIP: "192.168.1.10",
	})
	if err != nil {
		t.Fatal(err)
	}
	downloadFile := filepath.Join(tmpDir, "download.json")
	if err := os.WriteFile(downloadFile, download, 0o600); err != nil {
		t.Fatal(err)
	}
	if out, err := exec.Command(sbPath, "check", "-c", downloadFile).CombinedOutput(); err != nil {
		t.Fatalf("sing-box check download.json failed: %v\n%s", err, out)
	}
	px, err := BuildProxyConfig(ProxyOptions{
		Nodes:        sampleNodes(),
		SelectedTag:  "🇭🇰 香港03",
		ProxyPort:    17891,
		ClashAPIPort: 19090,
	})
	if err != nil {
		t.Fatalf("BuildProxyConfig failed: %v", err)
	}
	pxFile := filepath.Join(tmpDir, "proxy.json")
	if err := os.WriteFile(pxFile, px, 0o644); err != nil {
		t.Fatal(err)
	}
	if out, err := exec.Command(sbPath, "check", "-c", pxFile).CombinedOutput(); err != nil {
		t.Fatalf("sing-box check proxy.json failed: %v\n%s", err, string(out))
	}
}

func TestDownloadIsolated(t *testing.T) {
	opts := GatewayOptions{Nodes: sampleNodes(), Mode: ModeDownload, ConsoleIP: "192.168.1.210", LANIP: "192.168.1.10",
		EnableDNS: true, EnableTUN: true, ProxyPort: 24242}
	raw, err := BuildGatewayConfig(opts)
	if err != nil {
		t.Fatal(err)
	}
	var cfg struct {
		Inbounds []struct {
			Type, Listen string
			Port         int `json:"listen_port"`
		}
		Route struct {
			Rules []struct {
				Source []string `json:"source_ip_cidr"`
				Invert bool
				Action string
			}
			Final string
		}
	}
	if err := json.Unmarshal(raw, &cfg); err != nil {
		t.Fatal(err)
	}
	if len(cfg.Inbounds) != 1 || cfg.Inbounds[0].Listen != opts.LANIP || cfg.Inbounds[0].Type != "http" || cfg.Inbounds[0].Port != opts.ProxyPort {
		t.Fatal("download must bind only one HTTP listener on LAN")
	}
	rule := cfg.Route.Rules[0]
	if cfg.Route.Final != "proxy" || !rule.Invert || rule.Action != "reject" || !slices.Equal(rule.Source, []string{opts.ConsoleIP + "/32"}) {
		t.Fatal("missing source restriction")
	}
	for _, addr := range []string{"", "0.0.0.0", "203.0.113.1", opts.LANIP, "::1"} {
		opts.ConsoleIP = addr
		if _, err := BuildGatewayConfig(opts); err == nil {
			t.Fatalf("accepted unsupported console %q", addr)
		}
	}
}

func TestProbeConfigOnlyListensOnLoopbackController(t *testing.T) {
	raw, err := BuildProxyConfig(ProxyOptions{Nodes: sampleNodes(), ProbeOnly: true, ClashAPIPort: 34601})
	if err != nil {
		t.Fatal(err)
	}
	var cfg struct {
		Inbounds     []any
		Experimental struct {
			API struct {
				Controller string `json:"external_controller"`
			} `json:"clash_api"`
		}
	}
	if err := json.Unmarshal(raw, &cfg); err != nil {
		t.Fatal(err)
	}
	if len(cfg.Inbounds) != 0 || cfg.Experimental.API.Controller != "127.0.0.1:34601" {
		t.Fatal("unexpected preflight listeners")
	}
}

func TestConsoleDNSIsolation(t *testing.T) {
	nodes := sampleNodes()
	opts := GatewayOptions{Nodes: nodes, ConsoleIP: "192.168.1.210", EnableTUN: true,
		LANIP: "192.168.1.148", LANInterface: "Ethernet"}
	data, err := BuildGatewayConfig(opts)
	if err != nil {
		t.Fatal(err)
	}
	var cfg struct {
		Inbounds []struct {
			Excluded []string `json:"route_exclude_address"`
		}
		Outbounds []map[string]any
		DNS       struct{ Servers []map[string]any }
	}
	if err := json.Unmarshal(data, &cfg); err != nil {
		t.Fatal(err)
	}
	routes := cfg.Inbounds[0].Excluded
	if !slices.Contains(routes, "223.5.5.5/32") || !slices.Contains(routes, "119.29.29.29/32") ||
		slices.Contains(routes, SwitchFallbackDNS+"/32") {
		t.Fatalf("incorrect DNS routes: %v", routes)
	}
	for _, ob := range append(cfg.Outbounds[1:], cfg.DNS.Servers[1]) {
		if ob["inet4_bind_address"] != opts.LANIP {
			t.Fatalf("missing LAN source for %v", ob["tag"])
		}
	}
	if nodes[0].Outbound["inet4_bind_address"] != nil {
		t.Fatal("mutated stored node")
	}
}

func TestConsoleScope(t *testing.T) {
	opts := GatewayOptions{Nodes: sampleNodes(), EnableTUN: true, Mode: ModeConsoleOnly, LANInterface: "以太网"}
	if _, err := BuildGatewayConfig(opts); err == nil {
		t.Fatal("missing console IP accepted")
	}
	opts.ConsoleIP = "192.168.1.210"
	data, err := BuildGatewayConfig(opts)
	if err != nil {
		t.Fatal(err)
	}
	var cfg struct {
		Route struct {
			Interface string `json:"default_interface"`
			Auto      bool   `json:"auto_detect_interface"`
			Rules     []struct {
				Outbound string
				Inbound  string
				Action   string
				Port     int
				Rules    []struct {
					Inbound string
					CIDR    []string `json:"source_ip_cidr"`
					Invert  bool
				}
			}
		}
		Inbounds []struct {
			Tag, Listen string
			DNSMode     string `json:"dns_mode"`
		}
	}
	if err := json.Unmarshal(data, &cfg); err != nil {
		t.Fatal(err)
	}
	first := cfg.Route.Rules[0]
	if cfg.Route.Interface != opts.LANInterface || cfg.Route.Auto || cfg.Inbounds[0].DNSMode != "disabled" {
		t.Fatal("console mode must pin the uplink and leave Windows DNS alone")
	}
	if dns := cfg.Route.Rules[1]; dns.Inbound != "tun-in" || dns.Port != 53 || dns.Action != "hijack-dns" {
		t.Fatal("Switch DNS must be intercepted after PC bypass and before sniffing")
	}
	if first.Outbound != "direct" || len(first.Rules) != 2 || first.Rules[0].Inbound != "tun-in" || !first.Rules[1].Invert || first.Rules[1].CIDR[0] != opts.ConsoleIP+"/32" {
		t.Fatal("non-console traffic must bypass before DNS")
	}
	for _, in := range cfg.Inbounds {
		if in.Tag == "mixed-in" && in.Listen != "127.0.0.1" {
			t.Fatal("mixed-in must be loopback")
		}
	}
}

package config

import (
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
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

func TestConsoleScope(t *testing.T) {
	opts := GatewayOptions{Nodes: sampleNodes(), EnableTUN: true, Mode: ModeConsoleOnly}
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
			Rules []struct {
				Outbound string
				Rules    []struct {
					Inbound string
					CIDR    []string `json:"source_ip_cidr"`
					Invert  bool
				}
			}
		}
		Inbounds []struct{ Tag, Listen string }
	}
	if err := json.Unmarshal(data, &cfg); err != nil {
		t.Fatal(err)
	}
	first := cfg.Route.Rules[0]
	if first.Outbound != "direct" || len(first.Rules) != 2 || first.Rules[0].Inbound != "tun-in" || !first.Rules[1].Invert || first.Rules[1].CIDR[0] != opts.ConsoleIP+"/32" {
		t.Fatal("non-console traffic must bypass before DNS")
	}
	for _, in := range cfg.Inbounds {
		if in.Tag == "mixed-in" && in.Listen != "127.0.0.1" {
			t.Fatal("mixed-in must be loopback")
		}
	}
}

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
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    true,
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
		Nodes:        sampleNodes(),
		SelectedTag:  "🇯🇵 日本5",
		Mode:         ModeConsoleOnly,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
		EnableDNS:    true,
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

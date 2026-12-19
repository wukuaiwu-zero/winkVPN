package sub

import "testing"

func TestParseSingBoxJSON(t *testing.T) {
	sample := []byte(`{
		"outbounds": [
			{"type": "selector", "tag": "Ghelper", "outbounds": ["🇯🇵 日本5", "🇭🇰 香港03"]},
			{"type": "urltest", "tag": "auto", "outbounds": ["🇯🇵 日本5"]},
			{"type": "direct", "tag": "direct"},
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
					"reality": {"enabled": true, "public_key": "abc"}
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

	nodes, err := ParseSingBoxJSON(sample)
	if err != nil {
		t.Fatalf("ParseSingBoxJSON failed: %v", err)
	}
	if len(nodes) != 4 {
		t.Fatalf("expected 4 nodes, got %d", len(nodes))
	}

	if !nodes[0].SupportsUDP || nodes[0].Category != "gaming" || nodes[0].Region != "日本" {
		t.Fatalf("unexpected metadata for tuic node: %+v", nodes[0])
	}
	if !nodes[1].SupportsUDP || nodes[1].Category != "gaming" || nodes[1].Region != "香港" {
		t.Fatalf("unexpected metadata for hysteria2 node: %+v", nodes[1])
	}
	if !nodes[2].SupportsUDP || nodes[2].Category != "gaming" {
		t.Fatalf("unexpected metadata for vless node: %+v", nodes[2])
	}
	if nodes[3].SupportsUDP || nodes[3].Category != "download" {
		t.Fatalf("expected http node to be download-only, got: %+v", nodes[3])
	}
}

func TestParseClashYAML(t *testing.T) {
	sample := []byte(`
proxies:
  - name: "🇯🇵 日本5"
    type: tuic
    server: jp5.example.com
    port: 443
    uuid: 11111111-1111-1111-1111-111111111111
    password: secret
    congestion-controller: bbr
    udp-relay-mode: native
    skip-cert-verify: true
    alpn: [h3]
  - name: "🇭🇰 香港03"
    type: hysteria2
    server: hk3.example.com
    port: 443
    password: secret
    sni: hk3.example.com
    skip-cert-verify: true
  - name: "🇭🇰 香港02"
    type: vless
    server: hk2.example.com
    port: 443
    uuid: 11111111-1111-1111-1111-111111111111
    tls: true
    client-fingerprint: chrome
    reality-opts:
      public-key: pubkey123
      short-id: abcd
  - name: "🇭🇰 香港精品3"
    type: http
    server: hkhttp.example.com
    port: 443
    username: u
    password: p
    tls: true
`)

	nodes, err := ParseClashYAML(sample)
	if err != nil {
		t.Fatalf("ParseClashYAML failed: %v", err)
	}
	if len(nodes) != 4 {
		t.Fatalf("expected 4 nodes, got %d", len(nodes))
	}
	if nodes[0].Type != "tuic" || !nodes[0].SupportsUDP {
		t.Fatalf("expected tuic node, got %+v", nodes[0])
	}
	if nodes[2].Type != "vless" || nodes[2].Outbound["tls"] == nil {
		t.Fatalf("expected vless reality node, got %+v", nodes[2])
	}
	if nodes[3].Type != "http" || nodes[3].SupportsUDP {
		t.Fatalf("expected http non-udp node, got %+v", nodes[3])
	}
}

func TestParseClashYAMLSocks5TLSHandling(t *testing.T) {
	sample := []byte(`
proxies:
  - name: "tls-socks"
    type: socks5
    server: tls.example.com
    port: 443
    username: u
    password: p
    tls: true
  - name: "plain-socks"
    type: socks5
    server: plain.example.com
    port: 1080
    username: u
    password: p
`)

	nodes, err := ParseClashYAML(sample)
	if err != nil {
		t.Fatalf("ParseClashYAML failed: %v", err)
	}
	if len(nodes) != 1 {
		t.Fatalf("expected 1 node (skipping tls socks5), got %d: %+v", len(nodes), nodes)
	}
	if nodes[0].Tag != "plain-socks" || nodes[0].Type != "socks" {
		t.Fatalf("unexpected parsed node: %+v", nodes[0])
	}
	if _, hasTLS := nodes[0].Outbound["tls"]; hasTLS {
		t.Fatalf("plain socks5 outbound must not contain tls field: %+v", nodes[0].Outbound)
	}
}

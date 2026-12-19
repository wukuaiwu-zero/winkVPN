package sub

import (
	"encoding/base64"
	"errors"
	"strings"

	"gopkg.in/yaml.v3"
)

type clashConfig struct {
	Proxies []map[string]any `yaml:"proxies"`
}

// ParseClashYAML parses Clash / Clash.Meta (Mihomo) YAML (or base64-wrapped YAML) into sing-box outbounds.
func ParseClashYAML(raw []byte) ([]Node, error) {
	data := raw
	var cfg clashConfig
	if err := yaml.Unmarshal(data, &cfg); err != nil || len(cfg.Proxies) == 0 {
		// Try base64 decode in case subscription returned encoded YAML.
		trimmed := strings.TrimSpace(string(raw))
		if dec, berr := decodeBase64Flexible(trimmed); berr == nil {
			var cfg2 clashConfig
			if yerr := yaml.Unmarshal(dec, &cfg2); yerr == nil && len(cfg2.Proxies) > 0 {
				cfg = cfg2
			}
		}
	}
	if len(cfg.Proxies) == 0 {
		return nil, errors.New("no proxies in Clash YAML")
	}

	var nodes []Node
	seen := make(map[string]int)
	for _, p := range cfg.Proxies {
		ob, tag, ok := clashProxyToSingBox(p)
		if !ok {
			continue
		}
		tag = ensureUniqueTag(tag, seen)
		ob["tag"] = tag
		node := buildNodeMeta(tag, ob)
		if udp, ok := p["udp"]; ok && !boolVal(udp) {
			node.SupportsUDP = false
			node.Category = "download"
			node.Tags = []string{"仅TCP下载"}
		}
		nodes = append(nodes, node)
	}
	if len(nodes) == 0 {
		return nil, errors.New("no supported proxy types in Clash YAML")
	}
	return nodes, nil
}

func decodeBase64Flexible(s string) ([]byte, error) {
	s = strings.ReplaceAll(s, "\n", "")
	s = strings.ReplaceAll(s, "\r", "")
	if b, err := base64.StdEncoding.DecodeString(s); err == nil {
		return b, nil
	}
	return base64.RawStdEncoding.DecodeString(s)
}

func clashProxyToSingBox(p map[string]any) (map[string]any, string, bool) {
	name := strVal(p["name"])
	typ := strings.ToLower(strVal(p["type"]))
	server := strVal(p["server"])
	port := intVal(p["port"])
	if name == "" || typ == "" || server == "" || port <= 0 {
		return nil, "", false
	}

	ob := map[string]any{
		"tag":         name,
		"server":      server,
		"server_port": port,
	}

	switch typ {
	case "http":
		ob["type"] = "http"
		if u := strVal(p["username"]); u != "" {
			ob["username"] = u
		}
		if pw := strVal(p["password"]); pw != "" {
			ob["password"] = pw
		}
		if tlsObj := buildClashTLS(p, false); tlsObj != nil {
			ob["tls"] = tlsObj
		}
	case "socks5", "socks":
		// sing-box v1.14 socks outbound does not support a "tls" field.
		if boolVal(p["tls"]) {
			return nil, "", false
		}
		ob["type"] = "socks"
		ob["version"] = "5"
		if u := strVal(p["username"]); u != "" {
			ob["username"] = u
		}
		if pw := strVal(p["password"]); pw != "" {
			ob["password"] = pw
		}
	case "ss", "shadowsocks":
		ob["type"] = "shadowsocks"
		ob["method"] = strVal(p["cipher"])
		ob["password"] = strVal(p["password"])
		if ob["method"] == "" {
			return nil, "", false
		}
	case "trojan":
		ob["type"] = "trojan"
		ob["password"] = strVal(p["password"])
		if tlsObj := buildClashTLS(p, true); tlsObj != nil {
			ob["tls"] = tlsObj
		}
		if tr := buildClashTransport(p); tr != nil {
			ob["transport"] = tr
		}
	case "vless":
		ob["type"] = "vless"
		ob["uuid"] = strVal(p["uuid"])
		if flow := strVal(p["flow"]); flow != "" {
			ob["flow"] = flow
		}
		if tlsObj := buildClashTLS(p, boolVal(p["tls"])); tlsObj != nil {
			ob["tls"] = tlsObj
		}
		if tr := buildClashTransport(p); tr != nil {
			ob["transport"] = tr
		}
	case "vmess":
		ob["type"] = "vmess"
		ob["uuid"] = strVal(p["uuid"])
		if sec := strVal(p["cipher"]); sec != "" {
			ob["security"] = sec
		} else {
			ob["security"] = "auto"
		}
		ob["alter_id"] = intVal(p["alterId"])
		if tlsObj := buildClashTLS(p, boolVal(p["tls"])); tlsObj != nil {
			ob["tls"] = tlsObj
		}
		if tr := buildClashTransport(p); tr != nil {
			ob["transport"] = tr
		}
	case "hysteria2", "hy2":
		ob["type"] = "hysteria2"
		ob["password"] = strVal(p["password"])
		if ob["password"] == "" {
			ob["password"] = strVal(p["auth"])
		}
		if up := intVal(p["up"]); up > 0 {
			ob["up_mbps"] = up
		}
		if down := intVal(p["down"]); down > 0 {
			ob["down_mbps"] = down
		}
		if obfs := strVal(p["obfs"]); obfs != "" {
			ob["obfs"] = map[string]any{
				"type":     obfs,
				"password": strVal(p["obfs-password"]),
			}
		}
		if tlsObj := buildClashTLS(p, true); tlsObj != nil {
			ob["tls"] = tlsObj
		}
	case "tuic":
		ob["type"] = "tuic"
		ob["uuid"] = strVal(p["uuid"])
		ob["password"] = strVal(p["password"])
		if cc := strVal(p["congestion-controller"]); cc != "" {
			ob["congestion_control"] = cc
		}
		if urm := strVal(p["udp-relay-mode"]); urm != "" {
			ob["udp_relay_mode"] = urm
		}
		if tlsObj := buildClashTLS(p, true); tlsObj != nil {
			ob["tls"] = tlsObj
		}
	default:
		return nil, "", false
	}

	return ob, name, true
}

func buildClashTLS(p map[string]any, forceEnabled bool) map[string]any {
	enabled := forceEnabled || boolVal(p["tls"])
	ro := mapVal(p["reality-opts"])
	if !enabled && len(ro) == 0 {
		return nil
	}
	tls := map[string]any{"enabled": true}
	if sni := strVal(p["sni"]); sni != "" {
		tls["server_name"] = sni
	} else if sni := strVal(p["servername"]); sni != "" {
		tls["server_name"] = sni
	}
	if boolVal(p["skip-cert-verify"]) {
		tls["insecure"] = true
	}
	if alpn := sliceStrVal(p["alpn"]); len(alpn) > 0 {
		tls["alpn"] = alpn
	}
	if fp := strVal(p["client-fingerprint"]); fp != "" {
		tls["utls"] = map[string]any{
			"enabled":     true,
			"fingerprint": fp,
		}
	}
	if len(ro) > 0 {
		reality := map[string]any{"enabled": true}
		if pk := strVal(ro["public-key"]); pk != "" {
			reality["public_key"] = pk
		}
		if sid := strVal(ro["short-id"]); sid != "" {
			reality["short_id"] = sid
		}
		tls["reality"] = reality
	}
	return tls
}

func buildClashTransport(p map[string]any) map[string]any {
	net := strings.ToLower(strVal(p["network"]))
	switch net {
	case "ws":
		wsOpts := mapVal(p["ws-opts"])
		tr := map[string]any{"type": "ws"}
		if path := strVal(wsOpts["path"]); path != "" {
			tr["path"] = path
		}
		if headers := mapVal(wsOpts["headers"]); len(headers) > 0 {
			tr["headers"] = headers
		}
		return tr
	case "grpc":
		grpcOpts := mapVal(p["grpc-opts"])
		tr := map[string]any{"type": "grpc"}
		if sn := strVal(grpcOpts["grpc-service-name"]); sn != "" {
			tr["service_name"] = sn
		}
		return tr
	default:
		return nil
	}
}

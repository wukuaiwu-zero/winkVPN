package sub

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strconv"
	"strings"
	"time"

	"gopkg.in/yaml.v3"
)

// Node represents a normalized proxy outbound and its metadata for UI/routing.
type Node struct {
	Tag         string         `json:"tag"`
	Type        string         `json:"type"`
	Server      string         `json:"server,omitempty"`
	ServerPort  int            `json:"server_port,omitempty"`
	SupportsUDP bool           `json:"supports_udp"`
	Category    string         `json:"category"` // "gaming" or "download"
	Region      string         `json:"region"`
	Tags        []string       `json:"tags,omitempty"`
	Outbound    map[string]any `json:"outbound"`
}

// FetchResult holds parsed nodes and source format metadata.
type FetchResult struct {
	Format string `json:"format"` // "sing-box" or "clash"
	Nodes  []Node `json:"nodes"`
}

var skippedSingBoxTypes = map[string]bool{
	"selector": true,
	"urltest":  true,
	"direct":   true,
	"block":    true,
	"dns":      true,
}

// FetchAndParse fetches a subscription URL preferring sing-box JSON (to unlock
// TUIC/Hysteria2/VLESS UDP nodes on providers like Ghelper) and falls back to
// Clash/Mihomo YAML.
func FetchAndParse(ctx context.Context, subURL string) (*FetchResult, error) {
	subURL = strings.TrimSpace(subURL)
	if subURL == "" {
		return nil, errors.New("订阅链接不能为空")
	}

	client := &http.Client{Timeout: 20 * time.Second}

	// 1. Try sing-box User-Agent first.
	body, err := fetchWithUA(ctx, client, subURL, "sing-box/1.12.0")
	if err == nil {
		if nodes, perr := ParseSingBoxJSON(body); perr == nil && len(nodes) > 0 {
			return &FetchResult{Format: "sing-box", Nodes: nodes}, nil
		}
		if nodes, perr := ParseClashYAML(body); perr == nil && len(nodes) > 0 {
			return &FetchResult{Format: "clash", Nodes: nodes}, nil
		}
	}

	// 2. Fallback to clash.meta User-Agent.
	body2, err2 := fetchWithUA(ctx, client, subURL, "clash.meta/1.18.0")
	if err2 != nil {
		if err != nil {
			return nil, fmt.Errorf("拉取订阅失败: %w", err2)
		}
		return nil, fmt.Errorf("拉取订阅失败: %w", err2)
	}

	if nodes, perr := ParseSingBoxJSON(body2); perr == nil && len(nodes) > 0 {
		return &FetchResult{Format: "sing-box", Nodes: nodes}, nil
	}
	if nodes, perr := ParseClashYAML(body2); perr == nil && len(nodes) > 0 {
		return &FetchResult{Format: "clash", Nodes: nodes}, nil
	}

	return nil, errors.New("未能从订阅内容解析出有效节点（支持 sing-box JSON 与 Clash/Mihomo YAML）")
}

func fetchWithUA(ctx context.Context, client *http.Client, url, ua string) ([]byte, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return nil, err
	}
	req.Header.Set("User-Agent", ua)
	resp, err := client.Do(req)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		return nil, fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	return io.ReadAll(io.LimitReader(resp.Body, 8<<20))
}

// ParseSingBoxJSON parses a sing-box configuration JSON and extracts normalized proxy nodes.
func ParseSingBoxJSON(raw []byte) ([]Node, error) {
	var doc struct {
		Outbounds []map[string]any `json:"outbounds"`
	}
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, err
	}
	if len(doc.Outbounds) == 0 {
		return nil, errors.New("no outbounds in sing-box JSON")
	}

	var nodes []Node
	seen := make(map[string]int)
	for _, ob := range doc.Outbounds {
		typ, _ := ob["type"].(string)
		tag, _ := ob["tag"].(string)
		if typ == "" || tag == "" || skippedSingBoxTypes[typ] {
			continue
		}
		clean := sanitizeSingBoxOutbound(ob)
		tag = ensureUniqueTag(tag, seen)
		clean["tag"] = tag
		nodes = append(nodes, buildNodeMeta(tag, clean))
	}
	if len(nodes) == 0 {
		return nil, errors.New("no usable proxy outbounds in sing-box JSON")
	}
	return nodes, nil
}

func sanitizeSingBoxOutbound(ob map[string]any) map[string]any {
	out := make(map[string]any, len(ob))
	for k, v := range ob {
		// Remove empty string values or legacy unsupported fields if needed.
		if k == "domain_strategy" && v == "" {
			continue
		}
		out[k] = v
	}
	if typ, _ := out["type"].(string); typ == "socks5" {
		out["type"] = "socks"
		out["version"] = "5"
	}
	return out
}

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
		nodes = append(nodes, buildNodeMeta(tag, ob))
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
		ob["type"] = "socks"
		ob["version"] = "5"
		if u := strVal(p["username"]); u != "" {
			ob["username"] = u
		}
		if pw := strVal(p["password"]); pw != "" {
			ob["password"] = pw
		}
		if tlsObj := buildClashTLS(p, false); tlsObj != nil {
			ob["tls"] = tlsObj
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

func buildNodeMeta(tag string, ob map[string]any) Node {
	typ, _ := ob["type"].(string)
	server, _ := ob["server"].(string)
	port := intVal(ob["server_port"])

	supportsUDP := false
	switch typ {
	case "tuic", "hysteria2", "vless", "trojan", "shadowsocks", "vmess", "wireguard":
		supportsUDP = true
	case "socks":
		// SOCKS5 typically supports UDP unless server blocks UDP Associate; mark true so STUN test can verify.
		supportsUDP = true
	case "http":
		supportsUDP = false
	}

	category := "download"
	if supportsUDP && typ != "socks" {
		category = "gaming"
	}

	var tags []string
	if supportsUDP {
		if typ == "socks" {
			tags = append(tags, "SOCKS5")
		} else {
			tags = append(tags, "全协议UDP")
		}
	} else {
		tags = append(tags, "仅TCP下载")
	}

	upper := strings.ToUpper(tag)
	if strings.Contains(upper, "[CM]") || strings.Contains(upper, "移动") {
		tags = append(tags, "移动优化")
	}

	return Node{
		Tag:         tag,
		Type:        typ,
		Server:      server,
		ServerPort:  port,
		SupportsUDP: supportsUDP,
		Category:    category,
		Region:      detectRegion(tag),
		Tags:        tags,
		Outbound:    ob,
	}
}

func detectRegion(tag string) string {
	switch {
	case strings.Contains(tag, "日本") || strings.Contains(tag, "JP") || strings.Contains(tag, "东京") || strings.Contains(tag, "大阪"):
		return "日本"
	case strings.Contains(tag, "香港") || strings.Contains(tag, "HK"):
		return "香港"
	case strings.Contains(tag, "新加坡") || strings.Contains(tag, "SG") || strings.Contains(tag, "狮城"):
		return "新加坡"
	case strings.Contains(tag, "台湾") || strings.Contains(tag, "TW"):
		return "台湾"
	case strings.Contains(tag, "韩") || strings.Contains(tag, "KR"):
		return "韩国"
	case strings.Contains(tag, "美") || strings.Contains(tag, "US") || strings.Contains(tag, "硅谷") || strings.Contains(tag, "洛杉矶") || strings.Contains(tag, "西雅图") || strings.Contains(tag, "圣何塞"):
		return "美国"
	case strings.Contains(tag, "英") || strings.Contains(tag, "德") || strings.Contains(tag, "法"):
		return "欧洲"
	case strings.Contains(tag, "泰") || strings.Contains(tag, "印") || strings.Contains(tag, "马来"):
		return "东南亚"
	default:
		return "其他"
	}
}

func ensureUniqueTag(tag string, seen map[string]int) string {
	if c, ok := seen[tag]; ok {
		seen[tag] = c + 1
		return fmt.Sprintf("%s #%d", tag, c+1)
	}
	seen[tag] = 1
	return tag
}

func strVal(v any) string {
	if v == nil {
		return ""
	}
	switch x := v.(type) {
	case string:
		return strings.TrimSpace(x)
	case fmt.Stringer:
		return strings.TrimSpace(x.String())
	default:
		return strings.TrimSpace(fmt.Sprintf("%v", v))
	}
}

func intVal(v any) int {
	switch x := v.(type) {
	case int:
		return x
	case int64:
		return int(x)
	case float64:
		return int(x)
	case string:
		n, _ := strconv.Atoi(strings.TrimSpace(x))
		return n
	default:
		return 0
	}
}

func boolVal(v any) bool {
	switch x := v.(type) {
	case bool:
		return x
	case string:
		return strings.EqualFold(strings.TrimSpace(x), "true")
	default:
		return false
	}
}

func mapVal(v any) map[string]any {
	if m, ok := v.(map[string]any); ok {
		return m
	}
	return nil
}

func sliceStrVal(v any) []string {
	raw, ok := v.([]any)
	if !ok {
		if ss, ok2 := v.([]string); ok2 {
			return ss
		}
		return nil
	}
	out := make([]string, 0, len(raw))
	for _, item := range raw {
		if s := strVal(item); s != "" {
			out = append(out, s)
		}
	}
	return out
}

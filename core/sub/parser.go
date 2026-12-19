package sub

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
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
	Outbound    map[string]any `json:"outbound,omitempty"`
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

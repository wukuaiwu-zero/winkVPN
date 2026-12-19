package sub

import (
	"fmt"
	"strconv"
	"strings"
)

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

	if strVal(ob["network"]) == "tcp" || (typ == "socks" && strings.HasPrefix(strVal(ob["version"]), "4")) {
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

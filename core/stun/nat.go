package stun

import (
	"context"
	"fmt"
	"net"
	"time"
)

// NATResult describes a legacy NAT estimate and UDP connectivity via the proxy.
type NATResult struct {
	NATType      string `json:"nat_type"` // "NAT A", "NAT B", "NAT D", "NAT F"
	Label        string `json:"label"`
	SupportsUDP  bool   `json:"supports_udp"`
	ExternalAddr string `json:"external_addr,omitempty"`
	RTTMs        int64  `json:"rtt_ms"`
	Detail       string `json:"detail"`
}

var DefaultSTUNServers = []string{
	"stun.cloudflare.com:3478",
	"stun.l.google.com:19302",
	"stun.miwifi.com:3478",
	"stun.nextcloud.com:443",
}

// QuickRTT sends one binding request through a local SOCKS relay. It makes no NAT prediction.
func QuickRTT(ctx context.Context, socksAddr, server string) (int64, error) {
	if err := ctx.Err(); err != nil {
		return 0, err
	}
	assoc, err := openSOCKS5UDP(ctx, socksAddr)
	if err != nil {
		return 0, err
	}
	defer assoc.Close()
	_, _, elapsed, err := assoc.stunBind(ctx, server, false)
	if err != nil {
		return 0, err
	}
	return max(1, elapsed.Milliseconds()), nil
}

// TestViaSOCKS5 runs a STUN NAT classification test through a local SOCKS5 proxy
// (typically sing-box's mixed-in on 127.0.0.1:17891).
func TestViaSOCKS5(ctx context.Context, socksAddr string, servers []string) NATResult {
	if len(servers) < 2 {
		servers = DefaultSTUNServers
	}

	assoc, err := openSOCKS5UDP(ctx, socksAddr)
	if err != nil {
		return NATResult{
			NATType:     "NAT F",
			Label:       "UDP 不可用",
			SupportsUDP: false,
			Detail:      fmt.Sprintf("SOCKS5 UDP 握手失败: %v", err),
		}
	}
	defer assoc.Close()

	type probe struct {
		addr string
		rtt  time.Duration
	}
	var results []probe
	var changeAck bool
	var lastErr error
	seenTargets := make(map[string]bool)

	for _, srv := range servers {
		if ctx.Err() != nil {
			break
		}
		mapped, targetKey, rtt, err := assoc.stunBind(ctx, srv, false)
		if err != nil {
			lastErr = err
			continue
		}
		if seenTargets[targetKey] {
			continue
		}
		seenTargets[targetKey] = true
		results = append(results, probe{addr: mapped, rtt: rtt})

		// On the first responsive server, also try RFC3489 CHANGE-REQUEST (change IP + port)
		// to detect Full-Cone (NAT A). Many modern STUN servers ignore CHANGE-REQUEST,
		// so timeout only means NAT B rather than failure.
		if len(results) == 1 {
			if _, _, _, cerr := assoc.stunBind(ctx, srv, true); cerr == nil {
				changeAck = true
			}
		}

		if len(results) >= 2 {
			break
		}
	}

	if len(results) == 0 {
		detail := "节点不支持 UDP 转发或 STUN 请求超时"
		if lastErr != nil {
			detail = fmt.Sprintf("UDP 探测失败: %v", lastErr)
		}
		return NATResult{
			NATType:     "NAT F",
			Label:       "不支持 UDP",
			SupportsUDP: false,
			Detail:      detail,
		}
	}

	avgRTT := results[0].rtt.Milliseconds()
	if len(results) >= 2 {
		avgRTT = (results[0].rtt.Milliseconds() + results[1].rtt.Milliseconds()) / 2
	}

	if len(results) == 1 {
		return NATResult{
			NATType:      "NAT B",
			Label:        "UDP 可用（单服务器）",
			SupportsUDP:  true,
			ExternalAddr: results[0].addr,
			RTTMs:        avgRTT,
			Detail:       fmt.Sprintf("映射地址 %s，仅 1 台 STUN 响应", results[0].addr),
		}
	}

	if isIPv4Mapped(results[0].addr) == isIPv4Mapped(results[1].addr) && results[0].addr != results[1].addr {
		return NATResult{
			NATType:      "NAT D",
			Label:        "对称型 NAT（联机受限）",
			SupportsUDP:  true,
			ExternalAddr: fmt.Sprintf("%s / %s", results[0].addr, results[1].addr),
			RTTMs:        avgRTT,
			Detail:       "不同目标服务器映射端口不一致，部分 P2P 联机可能匹配失败",
		}
	}

	if isIPv4Mapped(results[0].addr) != isIPv4Mapped(results[1].addr) {
		addr := results[0].addr
		if isIPv4Mapped(results[1].addr) {
			addr = results[1].addr
		}
		return NATResult{
			NATType:      "NAT B",
			Label:        "UDP 可用（单栈比对）",
			SupportsUDP:  true,
			ExternalAddr: addr,
			RTTMs:        avgRTT,
			Detail:       fmt.Sprintf("映射地址 %s，两台 STUN 返回了不同 IP 协议族，已按单栈可用处理", addr),
		}
	}

	if changeAck {
		return NATResult{
			NATType:      "NAT A",
			Label:        "UDP 可用（收到变更请求响应）",
			SupportsUDP:  true,
			ExternalAddr: results[0].addr,
			RTTMs:        avgRTT,
			Detail:       fmt.Sprintf("两台 STUN 映射一致 (%s) ，实际 NAT 请在主机上确认", results[0].addr),
		}
	}

	return NATResult{
		NATType:      "NAT B",
		Label:        "UDP 可用（映射一致）",
		SupportsUDP:  true,
		ExternalAddr: results[0].addr,
		RTTMs:        avgRTT,
		Detail:       fmt.Sprintf("两台 STUN 映射一致 (%s)，请在主机上复测 NAT 和联机", results[0].addr),
	}
}

func isIPv4Mapped(addr string) bool {
	host, _, err := net.SplitHostPort(addr)
	if err != nil {
		return false
	}
	ip := net.ParseIP(host)
	return ip != nil && ip.To4() != nil
}

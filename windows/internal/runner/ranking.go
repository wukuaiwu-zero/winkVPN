package runner

import (
	"context"
	"fmt"
	"net"
	"os"
	"strings"
	"time"
	"winkvpn/core/config"
	"winkvpn/core/stun"
	"winkvpn/core/sub"
)

// Rating summarizes an isolated node test. It never contains addresses or credentials.
type Rating struct {
	Tag       string `json:"tag"`
	Score     int    `json:"score"`
	RTT       int64  `json:"rtt_ms"`
	Jitter    int64  `json:"jitter_ms"`
	Responses int    `json:"responses"`
	HTTP      int    `json:"http_ms"`
	Speed     int64  `json:"speed_bps"`
	Hint      string `json:"hint"`
}

// GameScore gives up to 55 points for replies, 20 for RTT, 12 for stability,
// 6 for a weak mapping estimate, 3 for transport and 4 for past results.
func GameScore(node sub.Node, r Rating, mapping string, history int) int {
	if !node.SupportsUDP || r.Responses < 2 || r.RTT <= 0 {
		return 0
	}
	score := 55*min(3, r.Responses)/3 + max(0, 20-int(r.RTT/10)) + max(0, 12-int(r.Jitter/4))
	score += map[string]int{"NAT A": 6, "NAT B": 4, "NAT D": 1}[mapping]
	switch strings.ToLower(node.Type) {
	case "tuic", "hysteria2", "wireguard":
		score += 3
	}
	return score + min(4, max(0, history))
}

// Evaluate uses a disposable loopback-only instance, never the active selectors.
func (r *Runner) Evaluate(ctx context.Context, node sub.Node, game bool, speed int64, history int) Rating {
	result := Rating{Tag: node.Tag, Hint: "本次未测通"}
	if !game {
		ms, err := r.ProbeNode(ctx, node)
		if err != nil || ms <= 0 {
			return result
		}
		result.HTTP = ms
		result.Speed = speed
		result.Score = max(1, 40-ms/10)
		result.Hint = "仅测 HTTP 可达性，暂无持续下载样本"
		if speed > 0 {
			result.Score = 60 + min(40, int(speed/250000))
			result.Hint = "参考主机持续下载均速"
		}
		return result
	}
	if !node.SupportsUDP {
		result.Hint = "不支持 UDP"
		return result
	}
	if ctx.Err() != nil {
		return result
	}
	dir, err := os.MkdirTemp(r.dataDir, "line-")
	if err != nil {
		return result
	}
	defer os.RemoveAll(dir)
	api, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		return result
	}
	sock, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		api.Close()
		return result
	}
	apiPort, proxyPort := api.Addr().(*net.TCPAddr).Port, sock.Addr().(*net.TCPAddr).Port
	cfg, err := config.BuildGatewayConfig(config.GatewayOptions{Nodes: []sub.Node{node}, SelectedTag: node.Tag, ProxyPort: proxyPort, ClashAPIPort: apiPort, LogLevel: "warn"})
	api.Close()
	sock.Close()
	if err != nil {
		return result
	}
	probe := NewRunner(r.singBoxPath, dir)
	if probe.Start(cfg, apiPort) != nil {
		return result
	}
	defer probe.Stop()
	relay := fmt.Sprintf("127.0.0.1:%d", proxyPort)
	var h Health
	for i := 0; i < 3; i++ {
		sample, cancel := context.WithTimeout(ctx, 1400*time.Millisecond)
		ms, err := stun.QuickRTT(sample, relay, stun.DefaultSTUNServers[i%2])
		cancel()
		h.record(time.Now(), ms, err == nil)
		if err == nil {
			result.Responses++
		}
	}
	result.RTT, result.Jitter = h.Average, h.Jitter
	result.Hint = fmt.Sprintf("UDP %d/3 次响应", result.Responses)
	mapping := ""
	if result.Responses >= 2 {
		sample, cancel := context.WithTimeout(ctx, 2800*time.Millisecond)
		nat := stun.TestViaSOCKS5(sample, relay, stun.DefaultSTUNServers[:2])
		cancel()
		if nat.SupportsUDP {
			mapping = nat.NATType
		}
		result.Hint += fmt.Sprintf(" · 平均 %d ms · 抖动 %d ms", result.RTT, result.Jitter)
	} else {
		result.Hint += " · 样本不足"
	}
	result.Score = GameScore(node, result, mapping, history)
	return result
}

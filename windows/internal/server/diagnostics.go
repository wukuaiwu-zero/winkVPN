package server

import (
	"context"
	"fmt"
	"net"
	"net/http"
	"time"
	"winkvpn/core/config"
)

type checkResult struct {
	Level string `json:"level"`
	Text  string `json:"text"`
}

func lookupSwitch(ctx context.Context, endpoint string) checkResult {
	ctx, cancel := context.WithTimeout(ctx, 3500*time.Millisecond)
	defer cancel()
	resolver := net.Resolver{PreferGo: true, Dial: func(ctx context.Context, network, _ string) (net.Conn, error) {
		return (&net.Dialer{}).DialContext(ctx, network, endpoint)
	}}
	ips, err := resolver.LookupIP(ctx, "ip4", "ctest.cdn.nintendo.net.")
	if err != nil || len(ips) == 0 {
		return checkResult{"warn", "本地 DNS 无有效应答，请核对监听和上游线路，并在主机复测。"}
	}
	for _, ip := range ips {
		if ip.IsGlobalUnicast() && !ip.IsPrivate() {
			return checkResult{"ok", "本地 DNS 已解析 ctest.cdn.nintendo.net，仍需主机测试转发路径。"}
		}
	}
	return checkResult{"warn", "DNS 返回非公网地址，请检查网络。"}
}

func (c *Controller) diagnostics(w http.ResponseWriter, r *http.Request) {
	repair := r.URL.Path == "/api/diagnosis/firewall"
	if repair {
		if !c.ops.TryLock() {
			writeErr(w, 409, "当前正在切换网络，请稍后重试")
			return
		}
		defer c.ops.Unlock()
		if !isLoopbackClient(r.RemoteAddr) || r.Header.Get("Content-Type") != "application/json" || !c.runner.IsRunning() {
			writeErr(w, 403, "请从本机控制台开启加速后修复")
			return
		}
	}
	s := c.Status()
	lite := s.Mode == config.ModeDownload
	dns := checkResult{"warn", "请开启网关后检测本地 DNS。"}
	if lite {
		dns = checkResult{"ok", "轻量下载沿用主机 DNS，无本地 DNS 监听。"}
	} else if s.Running {
		if s.DNSPortBusy {
			dns = checkResult{"warn", "本机 53 端口被占用。请在主机用备用 DNS 测试连接。"}
		} else if net.ParseIP(s.Net.PCIP).To4() != nil {
			dns = lookupSwitch(r.Context(), net.JoinHostPort(s.Net.PCIP, "53"))
		}
	}
	missing, err := c.gateway.Firewall(r.Context(), s.HTTPPort, s.ProxyPort, lite, s.Running && !s.DNSPortBusy, repair)
	fw := checkResult{"ok", "已确认本模式所需的程序和端口规则。仍须验证主机接入。"}
	if err != nil {
		fw = checkResult{"warn", "无法检查或修改防火墙，请在 Windows 中核对程序和专用网络权限。"}
	} else if missing > 0 {
		fw = checkResult{"warn", fmt.Sprintf("有 %d 条专用网络放行规则未确认。已存在的其他规则仍可能允许连接。", missing)}
	}
	if repair && err == nil && missing == 0 {
		c.runner.AppendLog("[WinkVPN] 已核对并补充本模式所需的专用网络防火墙规则")
	}
	writeJSON(w, 200, map[string]any{"dns": dns, "firewall": fw, "can_repair": err == nil && missing > 0 && s.Net.IsAdmin && s.Running && !repair})
}

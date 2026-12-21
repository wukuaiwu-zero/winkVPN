package gateway

import (
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

// Conflict reports a startup restriction or a non-fatal compatibility hint.
type Conflict struct {
	Code   string `json:"code"`
	Level  string `json:"level"`
	Reason string `json:"reason"`
	Advice string `json:"advice"`
}

type hostSignals struct {
	sdk, activeConsole, ics, dnsBusy, ownTun bool
	clients                                  []string
	tunnel                                   string
}

// ConflictMonitor shares a short-lived snapshot between desktop and phone polls.
type ConflictMonitor struct {
	mu      sync.Mutex
	checked time.Time
	signals hostSignals
	ip      string
	running bool
}

// Check always refreshes before a start. An existing DNS service is compatible
// with interception of the Switch fallback resolver by WinkTun.
func (m *ConflictMonitor) Check(info NetInfo, link LinkStatus, running, lite, refresh bool) []Conflict {
	m.mu.Lock()
	defer m.mu.Unlock()
	if refresh || time.Since(m.checked) > 5*time.Second || m.ip != info.PCIP || m.running != running {
		m.signals = inspectHost(info, running)
		m.checked = time.Now()
		m.ip, m.running = info.PCIP, running
	}
	return conflicts(m.signals, link, running, lite)
}

func consoleMarker(dir string, now time.Time) bool {
	data := filepath.Join(dir, "resources", "leishenSdk", "datacenter")
	info, err := os.Stat(filepath.Join(data, "acc_trait.json"))
	if err != nil || info.IsDir() || now.Sub(info.ModTime()) < 0 || now.Sub(info.ModTime()) > 45*time.Second {
		return false
	}
	path := filepath.Join(data, "accing.txt")
	stat, err := os.Stat(path)
	if err != nil || !stat.Mode().IsRegular() || stat.Size() > 4096 {
		return false
	}
	b, err := os.ReadFile(path)
	return err == nil && strings.Contains(strings.ToLower(string(b)), "gateproxy.dll")
}

func conflicts(h hostSignals, l LinkStatus, running, lite bool) []Conflict {
	var result []Conflict
	add := func(code, text, advice string, block bool) {
		level := "warn"
		if block && !lite {
			level = "block"
		}
		result = append(result, Conflict{code, level, text, advice})
	}
	if h.sdk && h.activeConsole {
		add("console", "检测到雷神主机加速正在运行", "请先停止雷神的主机加速，恢复 Switch 配网后再启动网关。", true)
	}
	if h.ownTun && !running && !lite {
		add("wink", "WinkTun 已存在", "检查是否有其他实例正在运行。", true)
	}
	if h.tunnel != "" {
		add("tunnel", "检测到活动隧道 "+h.tunnel, "请检查其他软件的 TUN 设置。", h.tunnel == l.OtherRoute && !running)
	}
	if len(h.clients) > 0 {
		add("clients", "后台存在 "+strings.Join(h.clients, "、"), "应用运行本身不影响启动，请避免同时开启多个网关。", false)
	}
	if !lite {
		if h.dnsBusy {
			add("dns", "电脑 53 端口无法独占", "已保留备用 DNS 路径，请按首页填写主机首选 DNS。", false)
		}
		if h.ics {
			add("ics", "Windows 共享服务正在运行", "如遇配网问题，请检查移动热点或网络共享。", false)
		}
		if !running && l.LANForwarding != nil && *l.LANForwarding {
			add("forwarding", "网卡转发原本已开启", "停止加速时将保留原状态。", false)
		}
	}
	return result
}

package server

import (
	"context"
	"encoding/json"
	"net/http"
	"time"
	"winkvpn/core/config"
	"winkvpn/windows/internal/storage"
)

type consolePresence struct {
	lastSeen   time.Time
	ip         string
	suppressed bool
}

func (p *consolePresence) suppress(now time.Time) {
	p.lastSeen = now
	p.suppressed = true
	p.ip = ""
}

// A stale neighbor entry is not a connection. Require two fresh observations.
// Never undo a manual stop while the same console is still present.
func (p *consolePresence) arrived(now time.Time, ip string, active bool) bool {
	if !active {
		p.ip = ""
		if now.Sub(p.lastSeen) >= 10*time.Minute {
			p.suppressed = false
		}
		return false
	}
	ready := !p.suppressed && ip != "" && ip == p.ip && now.Sub(p.lastSeen) <= 12*time.Second
	p.lastSeen, p.ip = now, ip
	if ready {
		p.suppress(now)
	}
	return ready
}

func (c *Controller) automationMessage(text string) {
	c.mu.Lock()
	c.automationNote = text
	c.mu.Unlock()
}

func (c *Controller) configureAutomation(w http.ResponseWriter, r *http.Request) {
	if !isLoopbackClient(r.RemoteAddr) {
		writeErr(w, 403, "请在电脑端设置自动化")
		return
	}
	var next storage.Automation
	dec := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048))
	dec.DisallowUnknownFields()
	if dec.Decode(&next) != nil {
		writeErr(w, 400, "无效的自动化设置")
		return
	}
	c.ops.Lock()
	defer c.ops.Unlock()
	st := c.store.Get()
	if next.OnConnect && (st.ConsoleMAC == "" || st.Mode == config.ModeGlobalRule) {
		writeErr(w, 400, "请先选择非全局模式并在「查找局域网设备」中绑定主机")
		return
	}
	if err := c.store.Update(func(s *storage.Settings) { s.Automation = next }); err != nil {
		writeErr(w, 500, "自动化设置保存失败")
		return
	}
	if next.OnConnect != st.Automation.OnConnect {
		c.presence = consolePresence{}
	}
	c.idle = idleTimer{}
	c.publishIdle(0)
	c.automationMessage("")
	writeJSON(w, 200, c.Status())
}

func (c *Controller) WatchConsole(ctx context.Context) {
	ticker := time.NewTicker(5 * time.Second)
	defer ticker.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case now := <-ticker.C:
			c.automationTick(now)
		}
	}
}

func (c *Controller) automationTick(now time.Time) {
	if !c.ops.TryLock() {
		return
	}
	defer c.ops.Unlock()
	if c.closing {
		return
	}
	st := c.store.Get()
	if c.runner.IsRunning() {
		c.presence.suppress(now)
		if (st.Automation.StopIdle || c.idle.phone) && st.Mode != config.ModeGlobalRule {
			c.watchIdle(now)
		}
		return
	}
	if !st.Automation.OnConnect || st.ConsoleMAC == "" || st.Mode == config.ModeGlobalRule {
		return
	}
	info, err := c.gateway.InspectLAN()
	if err != nil {
		return
	}
	ip, active, err := resolveConsole(info, st)
	if err != nil {
		c.automationMessage(err.Error())
		return
	}
	if !c.presence.arrived(now, ip, active) {
		return
	}
	if err := c.startBoostLocked(); err != nil {
		c.automationMessage("检测到主机，未能自动启动。请检查线路、权限和网关设置。")
		return
	}
	c.automationMessage("已识别绑定的 Switch，按所选线路启动加速。")
}

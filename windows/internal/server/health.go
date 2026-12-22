package server

import (
	"context"
	"fmt"
	"time"
	"winkvpn/core/config"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

type backup struct {
	tag   string
	score int
	at    time.Time
}

func gameLock(st storage.Settings) bool {
	switch st.Game {
	case "hunter", "kart", "dance", "play":
		return true
	}
	return st.ScenePreset == "p2p_strict"
}

// Caller owns c.mu and c.ops. A selector change always starts a fresh window.
func (c *Controller) beginHealth(st storage.Settings) {
	c.health.Stop()
	relay := ""
	for _, n := range st.Nodes {
		if n.Tag == st.SelectedTag && n.SupportsUDP && st.Mode != config.ModeDownload {
			relay = fmt.Sprintf("127.0.0.1:%d", st.ProxyPort)
		}
	}
	c.health = c.runner.MonitorLine(st.SelectedTag, relay, c.tryBackup)
}

func bestBackup(st storage.Settings, candidates []backup, now time.Time) string {
	region := ""
	for _, n := range st.Nodes {
		if n.Tag == st.SelectedTag {
			region = n.Region
		}
	}
	if region == "" || region == "其他" {
		return ""
	}
	var best backup
	for _, v := range candidates {
		if v.tag == st.SelectedTag || v.score <= best.score || now.Sub(v.at) > 10*time.Minute || v.at.After(now) {
			continue
		}
		for _, n := range st.Nodes {
			if n.Tag == v.tag && n.Region == region && n.SupportsUDP {
				best = v
				break
			}
		}
	}
	return best.tag
}

// Keep the line pinned across short gaps between lobby and match connections.
func udpProtected(stats *runner.ConsoleStats) bool {
	return stats != nil && (stats.MatchPinned || stats.UDP > 0 || stats.LastUDP > 0 && time.Since(time.UnixMilli(stats.LastUDP)) < time.Minute)
}

func (c *Controller) tryBackup(m *runner.Monitor) {
	if !c.ops.TryLock() {
		return
	}
	defer c.ops.Unlock()
	st := c.store.Get()
	if !st.AutoFailover || c.closing || !c.runner.IsRunning() || gameLock(st) {
		return
	}
	c.mu.Lock()
	if c.health != m || c.locked || time.Now().Before(c.cooldown) {
		c.mu.Unlock()
		return
	}
	tag := bestBackup(st, c.candidates, time.Now())
	msg := ""
	if stats := c.runner.Console(); stats == nil || udpProtected(stats) {
		msg = "联机保护生效或采样未就绪，已保留当前线路。"
	} else if tag == "" {
		msg = "缺少近期通过 UDP 检测的同地区备选，请用联机智能推荐检测。"
	}
	if msg != "" {
		c.failNote = msg
		c.failWaiting = true
		c.mu.Unlock()
		return
	}
	c.cooldown = time.Now().Add(2 * time.Minute)
	c.mu.Unlock()
	err := c.selectLocked(context.Background(), tag, false, true)
	msg = "连续三次 UDP 探测异常，已从 " + st.SelectedTag + " 切换至 " + tag + "。"
	if err != nil {
		msg = "自动切线失败，请手动检查线路。"
	}
	c.mu.Lock()
	c.failNote = msg
	c.failWaiting = false
	c.mu.Unlock()
	c.runner.AppendLog("[WinkVPN] " + msg)
}

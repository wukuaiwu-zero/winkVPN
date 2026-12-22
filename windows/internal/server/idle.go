package server

import (
	"encoding/json"
	"errors"
	"math"
	"net/http"
	"time"
	"winkvpn/core/config"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
)

type idleTimer struct {
	phone                 bool
	heartbeat, notified   time.Time
	quiet, last, deadline time.Time
	cancelled             bool
}

// Missing samples, sleep/resume gaps and lost connectivity never advance the timer.
func (i *idleTimer) observe(now time.Time, quiet bool) (remaining int, due bool) {
	if i.cancelled {
		return 0, false
	}
	if !quiet || now.Before(i.last) || now.Sub(i.last) > 12*time.Second {
		i.quiet, i.deadline = time.Time{}, time.Time{}
	}
	i.last = now
	if !quiet {
		return 0, false
	}
	if i.quiet.IsZero() {
		i.quiet = now
	}
	if now.Sub(i.quiet) < 10*time.Minute {
		return 0, false
	}
	if i.deadline.IsZero() {
		i.deadline = now.Add(time.Minute)
	}
	return max(0, int(math.Ceil(i.deadline.Sub(now).Seconds()))), !now.Before(i.deadline)
}

func quietConsole(now time.Time, s *runner.ConsoleStats, h *runner.Health) bool {
	if s == nil || !s.Seen || len(s.History) == 0 || s.Active != 0 || s.LastUDP > 0 || s.MatchPinned ||
		h == nil || h.State != "good" || len(h.History) == 0 {
		return false
	}
	healthAge := now.Sub(time.UnixMilli(h.History[len(h.History)-1].At))
	if healthAge < -time.Second || healthAge > 30*time.Second {
		return false
	}
	history := s.History
	last := time.UnixMilli(history[len(history)-1].At)
	if now.Sub(last) > 3*time.Second || last.Sub(now) > time.Second {
		return false
	}
	for idx := len(history) - 1; idx >= 0; idx-- {
		sample := history[idx]
		if now.Sub(time.UnixMilli(sample.At)) > 12*time.Second {
			break
		}
		if sample.Down+sample.Up >= 10*1024 || idx > 0 && sample.At-history[idx-1].At > 3000 {
			return false
		}
	}
	return true
}

func (c *Controller) publishIdle(seconds int) {
	c.mu.Lock()
	c.downloadWatch = c.idle.phone
	c.idleSeconds = seconds
	c.mu.Unlock()
}

func (c *Controller) watchIdle(now time.Time) {
	c.mu.Lock()
	health := c.health.Snapshot()
	active := c.activeLAN
	c.mu.Unlock()
	stats := c.runner.Console()
	quiet := quietConsole(now, stats, health) && active != nil && gateway.InspectLink(*active, false).LANReady
	sleep := c.idle.phone
	if sleep {
		if now.Sub(c.idle.heartbeat) > 25*time.Second {
			c.idle = idleTimer{cancelled: true}
			c.publishIdle(0)
			c.automationMessage("手机守候已断开，已取消本次自动停止和睡眠。")
			return
		}
		quiet = quiet && stats.Bytes >= 10_000_000 && gateway.SafeToSleep()
		if !quiet {
			c.idle.notified = time.Time{}
		}
	}
	left, due := c.idle.observe(now, quiet)
	c.publishIdle(left)
	if !due {
		return
	}
	if sleep && !c.idle.canSleep(now) {
		c.idle = idleTimer{cancelled: true}
		c.publishIdle(0)
		c.automationMessage("未收到手机倒计时确认，已取消睡眠。")
		return
	}
	if err := errors.Join(c.runner.Stop(), c.cleanup()); err != nil {
		c.automationMessage("停止后网络清理失败，请检查连接诊断。")
		return
	}
	c.automationMessage("主机已空闲，已自动停止加速。")
	if sleep && gateway.SafeToSleep() {
		if err := gateway.PowerControl("sleep"); err != nil {
			c.automationMessage("已停止加速，未能请求睡眠。")
		}
	}
}

func (i *idleTimer) canSleep(now time.Time) bool {
	return i.phone && !i.cancelled && !i.deadline.IsZero() && !now.Before(i.deadline) &&
		!i.notified.Before(i.deadline.Add(-time.Minute)) && now.Sub(i.notified) <= 15*time.Second &&
		!i.heartbeat.After(now.Add(time.Second)) && now.Sub(i.heartbeat) <= 15*time.Second
}

// Session-scoped lease. Losing the monitoring phone or dismissing its
// countdown must never leave an unattended, persistent power instruction.
func (c *Controller) watchDownload(w http.ResponseWriter, r *http.Request) {
	var body struct {
		StartedAt int64 `json:"started_at"`
		Arm       bool  `json:"arm"`
		Notified  bool  `json:"notified"`
	}
	if json.NewDecoder(http.MaxBytesReader(w, r.Body, 1024)).Decode(&body) != nil || body.StartedAt <= 0 {
		writeErr(w, 400, "缺少下载会话")
		return
	}
	c.ops.Lock()
	defer c.ops.Unlock()
	if c.closing || c.runner.StartedAtUnix() != body.StartedAt || c.store.Get().Mode != config.ModeDownload {
		writeErr(w, 409, "本次轻量下载已结束")
		return
	}
	if body.Arm {
		c.idle = idleTimer{phone: true}
		c.automationMessage("本次下载守候中。低流量不代表下载已完成。")
	} else if !c.idle.phone {
		writeErr(w, 409, "下载守候已取消")
		return
	}
	now := time.Now()
	c.idle.heartbeat = now
	if body.Notified && !c.idle.deadline.IsZero() {
		c.idle.notified = now
	}
	left := max(0, int(math.Ceil(c.idle.deadline.Sub(now).Seconds())))
	c.publishIdle(left)
	writeJSON(w, 200, map[string]any{"idle_seconds": left})
}

func (c *Controller) cancelIdle(w http.ResponseWriter, r *http.Request) {
	var body struct {
		StartedAt int64 `json:"started_at"`
	}
	if json.NewDecoder(http.MaxBytesReader(w, r.Body, 1024)).Decode(&body) != nil || body.StartedAt <= 0 {
		writeErr(w, 400, "缺少加速会话")
		return
	}
	c.ops.Lock()
	defer c.ops.Unlock()
	if c.runner.StartedAtUnix() != body.StartedAt {
		writeErr(w, 409, "会话已变化")
		return
	}
	c.idle = idleTimer{cancelled: true}
	c.publishIdle(0)
	c.automationMessage("本次加速已取消空闲自动停止。")
	writeJSON(w, 200, c.Status())
}

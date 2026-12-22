package server

import (
	"encoding/json"
	"errors"
	"math"
	"net/http"
	"time"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
)

type idleTimer struct {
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
	c.idleSeconds = seconds
	c.mu.Unlock()
}

func (c *Controller) watchIdle(now time.Time) {
	c.mu.Lock()
	health := c.health.Snapshot()
	active := c.activeLAN
	c.mu.Unlock()
	quiet := quietConsole(now, c.runner.Console(), health) && active != nil && gateway.InspectLink(*active, false).LANReady
	left, due := c.idle.observe(now, quiet)
	c.publishIdle(left)
	if !due {
		return
	}
	if err := errors.Join(c.runner.Stop(), c.cleanup()); err != nil {
		c.automationMessage("停止后网络清理失败，请检查连接诊断。")
		return
	}
	c.automationMessage("主机已空闲，已自动停止加速。")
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

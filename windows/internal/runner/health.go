package runner

import (
	"context"
	"math"
	"sync"
	"time"
	"winkvpn/core/stun"
)

// HealthPoint records a probe, including failures, on a single selected path.
type HealthPoint struct {
	At   int64   `json:"at"`
	RTT  int64   `json:"rtt_ms"`
	OK   bool    `json:"ok"`
	Loss float64 `json:"loss_rate"`
}

// Health is an independent copy of one line's rolling measurements.
type Health struct {
	Tag     string        `json:"tag"`
	Source  string        `json:"source"`
	State   string        `json:"state"`
	HTTP    int           `json:"http_ms"`
	RTT     int64         `json:"rtt_ms"`
	Average int64         `json:"avg_ms"`
	Jitter  int64         `json:"jitter_ms"`
	Loss    float64       `json:"loss_rate"`
	Bad     int           `json:"bad_streak"`
	History []HealthPoint `json:"history"`
}

func (h *Health) record(at time.Time, ms int64, ok bool) {
	if !ok {
		ms = 0
	}
	h.RTT = ms
	h.History = append(h.History, HealthPoint{At: at.UnixMilli(), RTT: ms, OK: ok})
	if len(h.History) > 60 {
		h.History = h.History[1:]
	}
	window := h.History[max(0, len(h.History)-10):]
	var n, sum, delta, last int64
	for _, p := range window {
		if !p.OK {
			continue
		}
		if n > 0 {
			delta += max(p.RTT-last, last-p.RTT)
		}
		sum += p.RTT
		last = p.RTT
		n++
	}
	h.Average = sum / max(n, 1)
	h.Jitter = delta / max(n-1, 1)
	h.Loss = math.Round(1000*(1-float64(n)/float64(len(window)))) / 10
	h.History[len(h.History)-1].Loss = h.Loss
	h.State = "good"
	if !ok || h.Loss >= 50 {
		h.State = "bad"
		h.Bad++
	} else {
		h.Bad = 0
		if h.Loss >= 10 || h.Jitter >= 30 || ms >= 170 {
			h.State = "warn"
		}
	}
}

// Monitor belongs to one core session and one main selector generation.
type Monitor struct {
	mu     sync.Mutex
	health Health
	cancel context.CancelFunc
}

// Stop cancels in-flight probes and the sampling timer.
func (m *Monitor) Stop() {
	if m != nil {
		m.cancel()
	}
}

// Snapshot returns isolated samples suitable for JSON encoding.
func (m *Monitor) Snapshot() *Health {
	if m == nil {
		return nil
	}
	m.mu.Lock()
	defer m.mu.Unlock()
	h := m.health
	h.History = append([]HealthPoint(nil), h.History...)
	return &h
}

// MonitorLine probes UDP every four seconds and HTTP every twenty seconds.
// Without a UDP-capable local relay only HTTP is sampled.
func (r *Runner) MonitorLine(tag, relay string, degraded func(*Monitor)) *Monitor {
	ctx, cancel := context.WithCancel(context.Background())
	m := &Monitor{health: Health{Tag: tag, Source: "http", State: "pending"}, cancel: cancel}
	if relay != "" {
		m.health.Source = "stun"
	}
	done := r.Done()
	go func() {
		select {
		case <-done:
			cancel()
		case <-ctx.Done():
		}
	}()
	go func() {
		ticker := time.NewTicker(4 * time.Second)
		defer ticker.Stop()
		for i := 0; ; i++ {
			if ctx.Err() != nil {
				return
			}
			sample, stop := context.WithTimeout(ctx, 3200*time.Millisecond)
			var delay int
			var err error
			var ms int64
			httpDue := relay == "" || i%5 == 0
			var wg sync.WaitGroup
			if httpDue {
				wg.Add(1)
				go func() { defer wg.Done(); delay, _ = r.TestDelay(sample, tag) }()
			}
			if relay != "" {
				ms, err = stun.QuickRTT(sample, relay, stun.DefaultSTUNServers[i%2])
			}
			wg.Wait()
			stop()
			if ctx.Err() != nil {
				return
			}
			if relay == "" {
				ms = int64(delay)
			}
			m.mu.Lock()
			if httpDue {
				m.health.HTTP = delay
			}
			m.health.record(time.Now(), ms, err == nil && ms > 0)
			bad := m.health.Bad
			m.mu.Unlock()
			if relay != "" && bad >= 3 && degraded != nil {
				degraded(m)
			}
			select {
			case <-ticker.C:
			case <-ctx.Done():
				return
			}
		}
	}()
	return m
}

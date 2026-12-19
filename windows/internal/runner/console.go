package runner

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"slices"
	"time"
)

// ConsoleStats samples ongoing proxied connections. Short transfers between
// polls are deliberately omitted instead of attributing PC traffic to a console.
type ConsoleStats struct {
	Active  int              `json:"active"`
	Seen    bool             `json:"seen"`
	DownBps int64            `json:"down_bps"`
	Peaks   map[string]int64 `json:"peaks"`
}

type connection struct {
	ID       string `json:"id"`
	Metadata struct {
		SourceIP string `json:"sourceIP"`
	} `json:"metadata"`
	Chains   []string `json:"chains"`
	Download int64    `json:"download"`
}

func measureConsole(ip string, rows []connection, previous map[string]int64, interval time.Duration, peaks map[string]int64) (*ConsoleStats, map[string]int64) {
	current := map[string]int64{}
	rates := map[string]int64{}
	stats := &ConsoleStats{Peaks: map[string]int64{}}
	for _, row := range rows {
		if row.Metadata.SourceIP != ip || len(row.Chains) < 2 || !slices.Contains(row.Chains, "proxy") {
			continue
		}
		current[row.ID] = row.Download
		if last, ok := previous[row.ID]; ok && interval > 0 && row.Download > last {
			rates[row.Chains[0]] += int64(float64(row.Download-last) / interval.Seconds())
		}
	}
	stats.Active = len(current)
	stats.Seen = stats.Active > 0
	for tag, rate := range rates {
		stats.DownBps += rate
		peaks[tag] = max(peaks[tag], rate)
	}
	for tag, rate := range peaks {
		stats.Peaks[tag] = rate
	}
	return stats, current
}

func (r *Runner) Console() *ConsoleStats {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.console
}

func (r *Runner) watchConsole(ctx context.Context, port int, ip string) {
	tick := time.NewTicker(time.Second)
	defer tick.Stop()
	client := http.Client{Timeout: 1500 * time.Millisecond}
	endpoint := fmt.Sprintf("http://127.0.0.1:%d/connections", port)
	var previous map[string]int64
	var last time.Time
	peaks := map[string]int64{}
	seen := false
	for {
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
		}
		req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
		if err != nil {
			return
		}
		var data struct {
			Connections []connection `json:"connections"`
		}
		resp, err := client.Do(req)
		var stats *ConsoleStats
		if err == nil {
			err = json.NewDecoder(io.LimitReader(resp.Body, 4<<20)).Decode(&data)
			resp.Body.Close()
			if resp.StatusCode == 200 && err == nil {
				now := time.Now()
				stats, previous = measureConsole(ip, data.Connections, previous, now.Sub(last), peaks)
				seen = seen || stats.Seen
				stats.Seen = seen
				last = now
			}
		}
		r.mu.Lock()
		if ctx.Err() == nil {
			r.console = stats
		}
		r.mu.Unlock()
	}
}

package runner

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"maps"
	"net/http"
	"slices"
	"time"
)

// ConsoleStats samples ongoing proxied connections. Short transfers between
// polls are deliberately omitted instead of attributing PC traffic to a console.
type ConsoleStats struct {
	MatchPinned    bool `json:"match_pinned,omitempty"`
	udpRun         int
	DownloadActive int                 `json:"download_active"`
	Bytes          int64               `json:"bytes"`
	Average        int64               `json:"average_bps"`
	Transfers      map[string]Transfer `json:"transfers,omitempty"`
	measured       time.Duration
	Active         int              `json:"active"`
	TCP            int              `json:"tcp"`
	UDP            int              `json:"udp"`
	Seen           bool             `json:"seen"`
	LastUDP        int64            `json:"last_udp,omitempty"`
	LastActive     int64            `json:"last_active,omitempty"`
	DownBps        int64            `json:"down_bps"`
	UpBps          int64            `json:"up_bps"`
	History        []Sample         `json:"history"`
	Peaks          map[string]int64 `json:"peaks"`
}

// Transfer summarizes intervals with observable download traffic per outbound.
type Transfer struct {
	Bytes  int64 `json:"bytes"`
	Millis int64 `json:"millis"`
}

// Sample describes one point in the console throughput chart.
type Sample struct {
	At   int64 `json:"at"`
	Down int64 `json:"down"`
	Up   int64 `json:"up"`
}

type counters struct{ download, upload int64 }

type connection struct {
	ID       string `json:"id"`
	Metadata struct {
		SourceIP string `json:"sourceIP"`
		Network  string `json:"network"`
	} `json:"metadata"`
	Chains   []string `json:"chains"`
	Download int64    `json:"download"`
	Upload   int64    `json:"upload"`
}

func measureConsole(ip string, rows []connection, previous map[string]counters, interval time.Duration, peaks map[string]int64) (*ConsoleStats, map[string]counters) {
	current := map[string]counters{}
	rates := map[string]int64{}
	stats := &ConsoleStats{Peaks: map[string]int64{}, Transfers: map[string]Transfer{}}
	for _, row := range rows {
		download := slices.Contains(row.Chains, "download_proxy")
		if row.Metadata.SourceIP != ip || len(row.Chains) < 2 || !(download || slices.Contains(row.Chains, "proxy")) {
			continue
		}
		if download {
			stats.DownloadActive++
		}
		current[row.ID] = counters{row.Download, row.Upload}
		switch row.Metadata.Network {
		case "tcp":
			stats.TCP++
		case "udp":
			stats.UDP++
		}
		if last, ok := previous[row.ID]; ok && interval > 0 {
			if row.Download > last.download {
				tag := row.Chains[0]
				delta := row.Download - last.download
				rates[tag] += int64(float64(delta) / interval.Seconds())
				transfer := stats.Transfers[tag]
				transfer.Bytes += delta
				transfer.Millis = interval.Milliseconds()
				stats.Transfers[tag] = transfer
				stats.Bytes += delta
			}
			stats.UpBps += int64(float64(max(0, row.Upload-last.upload)) / interval.Seconds())
		}
	}
	if stats.Bytes > 0 {
		stats.measured = interval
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

// Keep the history local to one run. Snapshots published to the HTTP handlers
// must never share writable backing arrays with the sampling goroutine.
func (s *ConsoleStats) record(now time.Time, previous *ConsoleStats) {
	if previous != nil {
		s.MatchPinned = previous.MatchPinned
		gap := now.UnixMilli() - previous.LastUDP
		if previous.UDP > 0 && gap > 0 && gap <= 2500 {
			s.udpRun = previous.udpRun
		}
		s.LastActive = previous.LastActive
		s.LastUDP = previous.LastUDP
		s.measured += previous.measured
		s.Bytes += previous.Bytes
		if s.Transfers == nil {
			s.Transfers = maps.Clone(previous.Transfers)
		} else {
			for tag, t := range previous.Transfers {
				cur := s.Transfers[tag]
				cur.Bytes += t.Bytes
				cur.Millis += t.Millis
				s.Transfers[tag] = cur
			}
		}
		from := 0
		for from < len(previous.History) && previous.History[from].At <= now.Add(-time.Minute).UnixMilli() {
			from++
		}
		s.History = slices.Clone(previous.History[from:])
	}
	if s.UDP > 0 {
		s.udpRun++
		// Keep a sustained multiplayer flow pinned through lobby/loading gaps.
		s.MatchPinned = s.MatchPinned || s.udpRun >= 8
		s.LastUDP = now.UnixMilli()
	}
	if s.Active > 0 {
		s.LastActive = now.UnixMilli()
	}
	if s.measured > 0 {
		s.Average = int64(float64(s.Bytes) / s.measured.Seconds())
	}
	s.Seen = s.LastActive != 0
	s.History = append(s.History, Sample{At: now.UnixMilli(), Down: s.DownBps, Up: s.UpBps})
}

// LastConsole keeps the last immutable sample until the next run, even after a core exit.
func (r *Runner) LastConsole() *ConsoleStats { r.mu.Lock(); defer r.mu.Unlock(); return r.lastConsole }

// Console returns the current immutable console snapshot.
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
	var previous map[string]counters
	var last time.Time
	peaks := map[string]int64{}
	var lastStats *ConsoleStats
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
				stats.record(now, lastStats)
				lastStats = stats
				last = now
			}
		}
		r.mu.Lock()
		if ctx.Err() == nil {
			r.console = stats
			if stats != nil {
				r.lastConsole = stats
			}
		}
		r.mu.Unlock()
	}
}

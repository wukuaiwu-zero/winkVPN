package server

import (
	"cmp"
	"context"
	"encoding/json"
	"net/http"
	"slices"
	"sync"
	"time"
	"winkvpn/core/config"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

func (c *Controller) captureLine() {
	h := c.health.Snapshot()
	if h == nil || c.lines == nil {
		return
	}
	c.lines[h.Tag] = storage.Line{Tag: h.Tag, Source: h.Source, Samples: min(len(h.History), 10), RTT: h.Average, Jitter: h.Jitter, Loss: h.Loss}
}

func (c *Controller) saveSession() {
	if c.lines == nil {
		return
	}
	c.captureLine()
	st := c.store.Get()
	entry := storage.Session{At: time.Now().UnixMilli(), Game: st.Game, Mode: st.Mode, Main: st.SelectedTag, Failed: c.runner.Failed()}
	if stats := c.runner.LastConsole(); stats != nil {
		entry.Bytes, entry.Average = stats.Bytes, stats.Average
		for tag, transfer := range stats.Transfers {
			line := c.lines[tag]
			line.Tag = tag
			line.Bytes = transfer.Bytes
			line.Millis = transfer.Millis
			line.Peak = stats.Peaks[tag]
			c.lines[tag] = line
		}
	}
	for _, line := range c.lines {
		entry.Lines = append(entry.Lines, line)
	}
	slices.SortFunc(entry.Lines, func(a, b storage.Line) int { return cmp.Compare(b.Bytes, a.Bytes) })
	c.lines = nil
	if err := c.store.Update(func(s *storage.Settings) {
		s.Sessions = append([]storage.Session{entry}, s.Sessions[:min(len(s.Sessions), 19)]...)
	}); err != nil {
		c.runner.AppendLog("[WinkVPN] 未能保存加速记录")
	}
}

func historyFor(st storage.Settings, tag string, live *runner.ConsoleStats) (int64, int) {
	var total, elapsed float64
	bonus := 0
	if slices.Contains(st.Favorites, tag) {
		bonus = 1
	}
	add := func(bytes, ms int64, age int) {
		if ms >= 5000 && bytes >= 1_000_000 {
			weight := float64(min(ms, 30_000)) / float64(1+age)
			total += float64(bytes) / float64(ms) * weight
			elapsed += weight
		}
	}
	if live != nil {
		t := live.Transfers[tag]
		add(t.Bytes, t.Millis, 0)
	}
	for age, s := range st.Sessions {
		if s.Failed {
			continue
		}
		for _, l := range s.Lines {
			if l.Tag != tag {
				continue
			}
			add(l.Bytes, l.Millis, age)
			if s.Game == st.Game && l.Source == "stun" && l.Samples >= 3 && l.Loss < 10 && l.Jitter < 30 && l.RTT > 0 {
				bonus = 4
			}
		}
	}
	if elapsed == 0 {
		return 0, bonus
	}
	return int64(total * 1000 / elapsed), bonus
}

func sortRatings(rows []runner.Rating, game bool) {
	slices.SortStableFunc(rows, func(a, b runner.Rating) int {
		if !game && a.Speed != b.Speed {
			return cmp.Compare(b.Speed, a.Speed)
		}
		if a.Score != b.Score {
			return cmp.Compare(b.Score, a.Score)
		}
		if !game {
			return cmp.Compare(a.HTTP, b.HTTP)
		}
		return cmp.Compare(a.RTT, b.RTT)
	})
}

// Each probe has its own loopback core and working directory. Keep tie ordering
// deterministic regardless of the order in which probes finish.
func probeBatch(ctx context.Context, nodes []sub.Node, probe func(context.Context, sub.Node) runner.Rating) []runner.Rating {
	rows := make([]runner.Rating, len(nodes))
	jobs := make(chan int, len(nodes))
	for i := range nodes {
		jobs <- i
	}
	close(jobs)
	var workers sync.WaitGroup
	for range min(3, len(nodes)) {
		workers.Go(func() {
			for i := range jobs {
				if ctx.Err() != nil {
					return
				}
				test, cancel := context.WithTimeout(ctx, 9*time.Second)
				rows[i] = probe(test, nodes[i])
				cancel()
			}
		})
	}
	workers.Wait()
	return slices.DeleteFunc(rows, func(row runner.Rating) bool { return row.Tag == "" })
}

func (c *Controller) smartSelect(w http.ResponseWriter, r *http.Request) {
	var body struct {
		Scene string   `json:"scene"`
		Quick bool     `json:"quick"`
		Tags  []string `json:"tags"`
	}
	if json.NewDecoder(http.MaxBytesReader(w, r.Body, 16384)).Decode(&body) != nil || len(body.Tags) < 1 || len(body.Tags) > 6 || (body.Scene != "game" && body.Scene != "download") {
		writeErr(w, 400, "请选择 1 到 6 条候选线路及用途")
		return
	}
	if !c.probeMu.TryLock() {
		writeErr(w, 409, "已有推荐任务正在运行")
		return
	}
	defer c.probeMu.Unlock()
	st := c.store.Get()
	game := body.Scene == "game"
	if game && st.Mode == config.ModeDownload {
		writeErr(w, 409, "联机测速请切换至主机网关")
		return
	}
	var nodes []sub.Node
	for i, tag := range body.Tags {
		if slices.Contains(body.Tags[:i], tag) {
			continue
		}
		for _, n := range st.Nodes {
			if n.Tag == tag && (!game || n.SupportsUDP) {
				nodes = append(nodes, n)
				break
			}
		}
	}
	if len(nodes) == 0 {
		writeErr(w, 400, "没有符合条件的订阅节点")
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 65*time.Second)
	defer cancel()
	live := c.runner.Console()
	probe := func(test context.Context, n sub.Node) runner.Rating {
		speed, bonus := historyFor(st, n.Tag, live)
		return c.runner.Evaluate(test, n, game, speed, bonus)
	}
	info, _ := c.gateway.InspectLAN()
	scope := scopeFor(st, body.Scene, info)
	var results []runner.Rating
	rechecked := false
	if body.Quick {
		if row, ok := c.lastRoute.recheck(ctx, time.Now(), scope, nodes, probe); ok {
			results = []runner.Rating{row}
			rechecked = true
		}
	}
	if !rechecked {
		results = probeBatch(ctx, nodes, probe)
	}
	var stable []backup
	for _, row := range results {
		if game && row.Responses == 3 && row.Jitter < 30 && row.RTT < 170 && row.Score > 0 {
			stable = append(stable, backup{row.Tag, row.Score, time.Now()})
		}
	}
	if r.Context().Err() != nil {
		return
	}
	sortRatings(results, game)
	c.ops.Lock()
	current := c.store.Get()
	valid := !c.closing && st.LastUpdated == current.LastUpdated && st.SubURL == current.SubURL && st.Game == current.Game && st.Mode == current.Mode
	if valid && game && !rechecked {
		c.mu.Lock()
		c.candidates = stable
		c.mu.Unlock()
	}
	c.ops.Unlock()
	if !valid {
		writeErr(w, 409, "配置已改变，请重新测评")
		return
	}
	best := ""
	if len(results) > 0 && results[0].Score > 0 {
		best = results[0].Tag
	}
	if !rechecked {
		c.lastRoute = routeHint{}
		if best != "" {
			c.lastRoute = routeHint{scope: scope, at: time.Now(), best: results[0]}
		}
	}
	writeJSON(w, 200, map[string]any{"best": best, "results": results, "rechecked": rechecked})
}

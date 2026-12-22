package server

import (
	"context"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

func TestProbeBatchBoundAndOrder(t *testing.T) {
	var active, peak atomic.Int32
	nodes := []sub.Node{{Tag: "a"}, {Tag: "b"}, {Tag: "c"}, {Tag: "d"}, {Tag: "e"}, {Tag: "f"}}
	barrier := make(chan struct{})
	ctx, cancel := context.WithTimeout(t.Context(), 3*time.Second)
	defer cancel()
	var released atomic.Bool
	probe := func(c context.Context, n sub.Node) runner.Rating {
		count := active.Add(1)
		defer active.Add(-1)
		for old := peak.Load(); old < count && !peak.CompareAndSwap(old, count); old = peak.Load() {
		}
		if count == 3 && released.CompareAndSwap(false, true) {
			close(barrier)
		}
		select {
		case <-barrier:
		case <-c.Done():
		}
		return runner.Rating{Tag: n.Tag}
	}
	rows := probeBatch(ctx, nodes, probe)
	if len(rows) != 6 || peak.Load() != 3 || active.Load() != 0 || ctx.Err() != nil {
		t.Fatal(rows, peak.Load())
	}
	for i, row := range rows {
		if row.Tag != nodes[i].Tag {
			t.Fatal("order")
		}
	}
	cancel()
	if len(probeBatch(ctx, nodes, probe)) != 0 {
		t.Fatal("started work after cancellation")
	}
}

func TestSmartDownload(t *testing.T) {
	st := storage.Settings{Game: "kart", Sessions: []storage.Session{{Game: "kart", Lines: []storage.Line{{Tag: "a", Bytes: 12000000, Millis: 6000, Source: "stun", RTT: 49, Samples: 5}, {Tag: "b", Bytes: 3000000, Millis: 100}}}}}
	speed, bonus := historyFor(st, "a", nil)
	if speed != 2000000 || bonus != 4 {
		t.Fatal(speed, bonus)
	}
	if n, _ := historyFor(st, "b", nil); n != 0 {
		t.Fatal("short peak")
	}
	rows := []runner.Rating{{Tag: "a", Score: 60, Speed: speed, HTTP: 200}, {Tag: "b", Score: 80, HTTP: 20}}
	sortRatings(rows, false)
	if rows[0].Tag != "a" {
		t.Fatal(rows)
	}
	sortRatings(rows, true)
	if rows[0].Tag != "b" {
		t.Fatal(rows)
	}
}
func TestProtectedUDPGaps(t *testing.T) {
	if !udpProtected(&runner.ConsoleStats{LastUDP: time.Now().Add(-40 * time.Second).UnixMilli()}) || udpProtected(&runner.ConsoleStats{LastUDP: time.Now().Add(-2 * time.Minute).UnixMilli()}) {
		t.Fatal("UDP hold")
	}
}

func TestSettingsAndSplitSelectionAPI(t *testing.T) {
	dir := t.TempDir()
	store, err := storage.NewStore(dir)
	if err != nil {
		t.Fatal(err)
	}
	err = store.Update(func(st *storage.Settings) {
		st.SelectedTag = "play"
		st.Nodes = []sub.Node{{Tag: "play", SupportsUDP: true}, {Tag: "dl"}, {Tag: "dl2"}}
	})
	if err != nil {
		t.Fatal(err)
	}
	c := NewController(store, runner.NewRunner("", dir), gateway.NewManager(), nil, nil)
	h := c.Handler()
	post := func(path, body string, expected int) {
		t.Helper()
		req := httptest.NewRequest("POST", "/api/"+path, strings.NewReader(body))
		req.RemoteAddr = "127.0.0.1:33333"
		rec := httptest.NewRecorder()
		h.ServeHTTP(rec, req)
		if rec.Code != expected {
			t.Fatalf("%s %d %s", path, rec.Code, rec.Body.String())
		}
	}
	post("settings", `{"scene_preset":"invalid"}`, 400)
	post("settings", `{"split_download":true,"download_tag":"dl","game":"hunter","scene_preset":"p2p_strict","auto_failover":true}`, 200)
	post("node/select", `{"download":true,"tag":"dl2"}`, 200)
	post("settings", `{"mode":"global_rule"}`, 200)
	st := store.Get()
	if st.SelectedTag != "play" || st.DownloadTag != "dl2" || !st.SplitDownload || !st.AutoFailover || !gameLock(st) {
		t.Fatal(st)
	}
	post("node/smart-select", `{"scene":"game","tags":["dl"]}`, 400)
	post("settings", `{"mode":"download_proxy"}`, 200)
	post("node/smart-select", `{"scene":"game","tags":["play"]}`, 409)
	post("node/select", `{"download":true,"tag":"dl"}`, 400)
}

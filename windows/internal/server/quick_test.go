package server

import (
	"errors"
	"net/http/httptest"
	"strings"
	"testing"

	"winkvpn/core/config"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

func quickTestController(t *testing.T) *Controller {
	t.Helper()
	dir := t.TempDir()
	store, err := storage.NewStore(dir)
	if err != nil {
		t.Fatal(err)
	}
	if err := store.Update(func(s *storage.Settings) {
		s.Nodes = []sub.Node{{Tag: "old", SupportsUDP: true}, {Tag: "game", SupportsUDP: true}, {Tag: "dl"}}
		s.SelectedTag = "old"
		s.Mode = "console_only"
		s.TrustedIPs = []string{"192.168.1.20"}
	}); err != nil {
		t.Fatal(err)
	}
	return NewController(store, runner.NewRunner("", dir), gateway.NewManager(), nil, nil)
}

func TestQuickStartChecksSnapshotAndRollsBack(t *testing.T) {
	c := quickTestController(t)
	snapshot := quickConfigFor(c.store.Get())
	stale := snapshot
	stale.Selected = "changed"
	starts := 0
	start := func() error {
		starts++
		if c.store.Get().SelectedTag != "game" {
			t.Fatal("wrong active choice")
		}
		return errors.New("failed start")
	}
	if c.startRecommendedLocked(stale, "game", start) == nil ||
		c.startRecommendedLocked(snapshot, "dl", start) == nil ||
		c.startRecommendedLocked(snapshot, "absent", start) == nil || starts != 0 {
		t.Fatal("started with an invalid configuration")
	}
	if c.startRecommendedLocked(snapshot, "game", start) == nil || starts != 1 || c.store.Get().SelectedTag != "old" {
		t.Fatal("failed startup did not restore selection")
	}
	if err := c.store.Update(func(s *storage.Settings) { s.Mode = config.ModeDownload }); err != nil {
		t.Fatal(err)
	}
	if err := c.startRecommendedLocked(quickConfigFor(c.store.Get()), "dl", func() error { return nil }); err != nil || c.store.Get().SelectedTag != "dl" {
		t.Fatal("download selection failed", err)
	}
}

func TestQuickActionsRequireTrustedPhoneAndMatchingSession(t *testing.T) {
	c := quickTestController(t)
	h := c.Handler()
	post := func(ip, path, body string, code int) {
		t.Helper()
		req := httptest.NewRequest("POST", "/api/"+path, strings.NewReader(body))
		req.RemoteAddr = ip + ":4321"
		rec := httptest.NewRecorder()
		h.ServeHTTP(rec, req)
		if rec.Code != code {
			t.Fatalf("got %d for %s, want %d", rec.Code, path, code)
		}
	}
	post("192.168.1.21", "boost/quick-start", "{}", 403)
	post("192.168.1.20", "boost/quick-start", "{}", 400)
	post("192.168.1.20", "boost/quick-start", `{"expected":{"mode":"download_proxy"},"tag":"dl"}`, 409)
	post("192.168.1.20", "power", `{"action":"stop-and-sleep"}`, 400)
	called := 0
	sleep := func(action string) error {
		called++
		if action != "sleep" || c.runner.IsRunning() || c.activeLAN != nil {
			t.Fatal("premature power action")
		}
		return nil
	}
	if err := c.stopAndSleep(1234, sleep); err == nil || called != 0 {
		t.Fatal("stale request accepted")
	}
	if err := c.stopAndSleep(0, sleep); err != nil || called != 1 {
		t.Fatal("idle sleep failed", err)
	}
}

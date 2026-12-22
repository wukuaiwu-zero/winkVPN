package server

import (
	"testing"
	"time"
	"winkvpn/windows/internal/runner"
)

func TestIdleContinuityAndCancel(t *testing.T) {
	var timer idleTimer
	now := time.Now()
	tick := func(quiet bool) (int, bool) { now = now.Add(5 * time.Second); return timer.observe(now, quiet) }
	for range 120 {
		if left, due := tick(true); left != 0 || due {
			t.Fatal("early timer")
		}
	}
	if left, due := tick(true); left != 60 || due {
		t.Fatal(left, due)
	}
	tick(false)
	now = now.Add(time.Hour)
	if left, due := tick(true); left != 0 || due {
		t.Fatal("resume counted as idle")
	}
	for range 131 {
		if _, due := tick(true); due {
			t.Fatal("early stop")
		}
	}
	if _, due := tick(true); !due {
		t.Fatal("no expiry")
	}
	timer.cancelled = true
	if _, due := tick(true); due {
		t.Fatal("ignored cancellation")
	}
}

func TestSleepRequiresFreshPhoneCountdown(t *testing.T) {
	now := time.Now()
	timer := idleTimer{phone: true, deadline: now, heartbeat: now}
	if timer.canSleep(now) {
		t.Fatal("missing notification")
	}
	timer.notified = now.Add(-5 * time.Second)
	if !timer.canSleep(now) || timer.canSleep(now.Add(time.Minute)) {
		t.Fatal("freshness check")
	}
	timer.cancelled = true
	if timer.canSleep(now) {
		t.Fatal("already cancelled")
	}
}

func TestQuietConsoleRejectsMissingSignals(t *testing.T) {
	now := time.Now()
	s := &runner.ConsoleStats{Seen: true, History: []runner.Sample{{At: now.UnixMilli()}}}
	h := &runner.Health{State: "good", History: []runner.HealthPoint{{At: now.UnixMilli(), OK: true}}}
	if !quietConsole(now, s, h) || quietConsole(now.Add(time.Minute), s, h) || quietConsole(now, s, nil) {
		t.Fatal("freshness")
	}
	s.Active = 1
	if quietConsole(now, s, h) {
		t.Fatal("open socket")
	}
	s.Active = 0
	s.LastUDP = now.Add(-30 * time.Minute).UnixMilli()
	if quietConsole(now, s, h) {
		t.Fatal("multiplayer session")
	}
}

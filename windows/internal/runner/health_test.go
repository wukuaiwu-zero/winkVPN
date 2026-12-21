package runner

import (
	"testing"
	"time"
)

func TestHealthWindow(t *testing.T) {
	m := &Monitor{}
	h := &m.health
	for _, ms := range []int64{40, 50, 0, 30} {
		h.record(time.Now(), ms, ms > 0)
	}
	if h.Average != 40 || h.Jitter != 15 || h.Loss != 25 || h.State != "warn" {
		t.Fatal(h)
	}
	for i := 0; i < 3; i++ {
		h.record(time.Now(), 0, false)
	}
	if h.Bad != 3 || h.State != "bad" {
		t.Fatal(h)
	}
	old := m.Snapshot()
	old.History[0].RTT = 99
	if h.History[0].RTT != 40 {
		t.Fatal("mutable snapshot")
	}
	for i := 0; i < 61; i++ {
		h.record(time.Now(), 55, true)
	}
	if h.Bad != 0 || h.State != "good" || len(h.History) != 60 || h.Loss != 0 || h.Jitter != 0 || h.Average != 55 {
		t.Fatal(h)
	}
}

package server

import (
	"testing"
	"time"
)

func TestConsoleArrivalRequiresFreshSamples(t *testing.T) {
	var p consolePresence
	now := time.Now()
	if p.arrived(now, "a", false) || p.arrived(now, "a", true) || p.arrived(now.Add(time.Second), "b", true) {
		t.Fatal("early start")
	}
	if !p.arrived(now.Add(6*time.Second), "b", true) {
		t.Fatal("missed arrival")
	}
	if p.arrived(now.Add(2*time.Minute), "b", false) || p.arrived(now.Add(3*time.Minute), "b", true) || p.arrived(now.Add(3*time.Minute+time.Second), "b", true) {
		t.Fatal("manual stop undone")
	}
	p.arrived(now.Add(15*time.Minute), "b", false)
	if p.arrived(now.Add(16*time.Minute), "b", true) || !p.arrived(now.Add(16*time.Minute+5*time.Second), "b", true) {
		t.Fatal("not rearmed")
	}
}

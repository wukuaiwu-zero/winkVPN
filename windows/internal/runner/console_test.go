package runner

import (
	"testing"
	"time"
)

func TestConsoleTraffic(t *testing.T) {
	const ip = "192.168.1.210"
	rows := []connection{
		{ID: "old", Chains: []string{"JP", "proxy"}, Download: 900},
		{ID: "new", Chains: []string{"HK", "proxy"}, Download: 1800},
		{ID: "direct", Chains: []string{"direct"}, Download: 8000},
		{ID: "pc", Chains: []string{"HK", "proxy"}, Download: 9000},
	}
	for i := range rows[:3] {
		rows[i].Metadata.SourceIP = ip
	}
	rows[3].Metadata.SourceIP = "172.19.0.1"
	peaks := map[string]int64{}
	s, prev := measureConsole(ip, rows, map[string]int64{"old": 100, "pc": 0, "direct": 0}, 2*time.Second, peaks)
	if s.Active != 2 || s.DownBps != 400 || s.Peaks["JP"] != 400 || len(s.Peaks) != 1 {
		t.Fatal(s)
	}
	rows[1].Download += 250
	next, _ := measureConsole(ip, rows, prev, time.Second, peaks)
	if next.Peaks["HK"] != 250 || next.Peaks["JP"] != 400 || len(s.Peaks) != 1 {
		t.Fatal(next)
	}
}

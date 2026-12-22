package runner

import (
	"testing"
	"time"
)

func TestPinMultiplayerAcrossLobby(t *testing.T) {
	now := time.Now()
	var prev *ConsoleStats
	for i := 0; i < 8; i++ {
		s := &ConsoleStats{UDP: 1}
		s.record(now.Add(time.Duration(i)*time.Second), prev)
		if s.MatchPinned != (i == 7) {
			t.Fatalf("pinned at sample %d", i)
		}
		prev = s
	}
	lobby := &ConsoleStats{}
	lobby.record(now.Add(4*time.Minute), prev)
	if !lobby.MatchPinned {
		t.Fatal("lost match protection")
	}
	start := &ConsoleStats{UDP: 1}
	start.record(now, nil)
	if start.MatchPinned {
		t.Fatal("pin leaked across runs")
	}
}

func TestConsoleTraffic(t *testing.T) {
	const ip = "192.168.1.210"
	rows := []connection{
		{ID: "old", Chains: []string{"JP", "proxy"}, Download: 900},
		{ID: "new", Chains: []string{"HK", "download_proxy"}, Download: 1800},
		{ID: "direct", Chains: []string{"direct"}, Download: 8000},
		{ID: "pc", Chains: []string{"HK", "proxy"}, Download: 9000},
	}
	for i := range rows[:3] {
		rows[i].Metadata.SourceIP = ip
	}
	rows[3].Metadata.SourceIP = "172.19.0.1"
	peaks := map[string]int64{}
	rows[0].Metadata.Network = "udp"
	rows[1].Metadata.Network = "tcp"
	rows[0].Upload = 260
	s, prev := measureConsole(ip, rows, map[string]counters{"old": {100, 60}, "pc": {}, "direct": {}}, 2*time.Second, peaks)
	if s.DownloadActive != 1 || s.TCP != 1 || s.UDP != 1 || s.UpBps != 100 {
		t.Fatalf("unexpected breakdown: %+v", s)
	}
	if s.Active != 2 || s.DownBps != 400 || s.Peaks["JP"] != 400 || len(s.Peaks) != 1 {
		t.Fatal(s)
	}
	rows[1].Download += 250
	next, _ := measureConsole(ip, rows, prev, time.Second, peaks)
	now := time.Now()
	s.record(now, nil)
	next.record(now.Add(time.Second), s)
	if next.Average != 350 || next.Bytes != 1050 || next.Transfers["HK"].Bytes != 250 || next.Transfers["JP"].Millis != 2000 || len(s.Transfers) != 1 {
		t.Fatal(next)
	}
	if next.Peaks["HK"] != 250 || next.Peaks["JP"] != 400 || len(s.Peaks) != 1 {
		t.Fatal(next)
	}
}

func TestConsoleHistory(t *testing.T) {
	now := time.Unix(2000, 0)
	first := &ConsoleStats{Active: 1, DownBps: 24, UpBps: 5}
	first.record(now, nil)
	next := &ConsoleStats{}
	next.record(now.Add(time.Second), first)
	if !next.Seen || next.LastActive != now.UnixMilli() || len(next.History) != 2 || next.History[0].Up != 5 {
		t.Fatal(next)
	}
	next.History[0].Down = 99
	if first.History[0].Down != 24 {
		t.Fatal("mutated an earlier snapshot")
	}
	later := &ConsoleStats{}
	later.record(now.Add(time.Minute), next)
	if !later.Seen || later.Active != 0 || len(later.History) != 2 || later.History[0].At != now.Add(time.Second).UnixMilli() {
		t.Fatal(later)
	}
}

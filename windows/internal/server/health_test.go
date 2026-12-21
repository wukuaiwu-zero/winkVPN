package server

import (
	"testing"
	"time"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/storage"
)

func TestFailoverGuards(t *testing.T) {
	now := time.Now()
	st := storage.Settings{SelectedTag: "a", Nodes: []sub.Node{{Tag: "a", Region: "日本", SupportsUDP: true}, {Tag: "b", Region: "日本", SupportsUDP: true}, {Tag: "c", Region: "日本"}, {Tag: "d", Region: "香港", SupportsUDP: true}}}
	choices := []backup{{"a", 99, now}, {"b", 65, now.Add(-11 * time.Minute)}, {"c", 99, now}, {"d", 95, now}}
	if bestBackup(st, choices, now) != "" {
		t.Fatal("unsafe backup")
	}
	choices = append(choices, backup{"b", 60, now})
	if bestBackup(st, choices, now) != "b" {
		t.Fatal("lost same region candidate")
	}
	for _, st.Game = range []string{"hunter", "kart", "dance", "play"} {
		if !gameLock(st) {
			t.Fatal(st.Game)
		}
	}
}

package server

import (
	"testing"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/storage"
)

func TestLearnedRoutesByGame(t *testing.T) {
	line := func(tag string, rtt int64) storage.Line {
		return storage.Line{Tag: tag, RTT: rtt, Source: "stun", Samples: 6}
	}
	st := storage.Settings{Game: "kart", Nodes: []sub.Node{{Tag: "A", SupportsUDP: true}, {Tag: "B", SupportsUDP: true}, {Tag: "C"}},
		Sessions: []storage.Session{
			{Game: "kart", Lines: []storage.Line{line("A", 200), line("B", 75), line("C", 10), {Tag: "C", Bytes: 30e6, Millis: 9000}}},
			{Game: "other", Lines: []storage.Line{line("A", 10), {Tag: "A", Bytes: 90e6, Millis: 100}}},
			{Game: "kart", Lines: []storage.Line{line("A", 5)}},
		}}
	if result := learnedRoutes(st); result["game"] != "B" || result["download"] != "C" {
		t.Fatal(result)
	}
	st.Game = "other"
	if result := learnedRoutes(st); result["game"] != "A" {
		t.Fatal(result)
	}
}

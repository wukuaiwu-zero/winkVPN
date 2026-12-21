package runner

import (
	"testing"
	"winkvpn/core/sub"
)

func TestGameScore(t *testing.T) {
	n := sub.Node{SupportsUDP: true, Type: "tuic"}
	good := Rating{Responses: 3, RTT: 40, Jitter: 4}
	score := func(mapping string) int { return GameScore(n, good, mapping, 0) }
	if !(score("NAT A") > score("NAT B") && score("NAT B") > score("NAT D") && score("NAT D") > score("")) {
		t.Fatal("weights")
	}
	if GameScore(n, Rating{Responses: 2, RTT: 200, Jitter: 70}, "NAT A", 4) >= score("NAT D") {
		t.Fatal("unstable route won")
	}
	if GameScore(n, Rating{Responses: 1, RTT: 5}, "NAT A", 4) != 0 {
		t.Fatal("insufficient probes")
	}
	n.SupportsUDP = false
	if score("NAT A") != 0 {
		t.Fatal("tcp")
	}
}

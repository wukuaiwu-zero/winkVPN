package server

import (
	"context"
	"testing"
	"time"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/runner"
)

func TestRecheckRequiresFreshLiveResult(t *testing.T) {
	scope := routeScope{scene: "game", game: "kart", local: "192.168.2.5"}
	now := time.Now()
	h := routeHint{scope: scope, at: now, best: runner.Rating{Tag: "A", Score: 80}}
	nodes := []sub.Node{{Tag: "A"}, {Tag: "B"}}
	row := runner.Rating{Tag: "A", Score: 82, Responses: 3, RTT: 40, Jitter: 6}
	calls := 0
	check := func(_ context.Context, n sub.Node) runner.Rating { calls++; return row }
	test := func(want bool) {
		t.Helper()
		if _, ok := h.recheck(t.Context(), now, scope, nodes, check); ok != want {
			t.Fatal("cache", want)
		}
	}
	test(true)
	row.Responses = 2
	test(false)
	scope.game = "play"
	test(false)
	scope = h.scope
	now = now.Add(6 * time.Minute)
	test(false)
	if calls != 2 {
		t.Fatalf("unexpected probes %d", calls)
	}
}

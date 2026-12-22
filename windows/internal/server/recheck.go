package server

import (
	"context"
	"time"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

// A hint only, never a cached success. The selected route must pass a live test.
type routeScope struct{ source, updated, scene, game, mode, preset, local, router, nic string }
type routeHint struct {
	scope routeScope
	at    time.Time
	best  runner.Rating
}

func scopeFor(st storage.Settings, scene string, info gateway.NetInfo) routeScope {
	return routeScope{st.SubURL, st.LastUpdated, scene, st.Game, st.Mode, st.ScenePreset, info.PCIP, info.RouterGateway, info.MAC}
}

func (h routeHint) recheck(ctx context.Context, now time.Time, scope routeScope, nodes []sub.Node, probe func(context.Context, sub.Node) runner.Rating) (runner.Rating, bool) {
	if scope != h.scope || scope.local == "" || now.Before(h.at) || now.Sub(h.at) >= 5*time.Minute || h.best.Score == 0 {
		return runner.Rating{}, false
	}
	for _, n := range nodes {
		if n.Tag != h.best.Tag {
			continue
		}
		test, cancel := context.WithTimeout(ctx, 6*time.Second)
		defer cancel()
		row := probe(test, n)
		ok := row.Score > 0 && test.Err() == nil
		if scope.scene == "game" {
			ok = ok && row.Responses == 3 && row.Jitter < 30 && row.RTT < 170 && row.Score+8 >= h.best.Score
		} else {
			ok = ok && row.HTTP > 0 && row.HTTP <= max(150, h.best.HTTP*2)
		}
		return row, ok
	}
	return runner.Rating{}, false
}

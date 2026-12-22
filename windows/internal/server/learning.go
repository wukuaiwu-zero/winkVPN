package server

import "winkvpn/windows/internal/storage"

type evidence struct {
	sum, weight float64
}

// Newest sessions come first. Bound each session's importance, so a single
// large transfer or an old outlier cannot dominate fresh measurements.
func learnedRoutes(st storage.Settings) map[string]string {
	game, download := map[string]evidence{}, map[string]evidence{}
	add := func(dst map[string]evidence, tag string, score, weight float64) {
		e := dst[tag]
		e.sum, e.weight = e.sum+score*weight, e.weight+weight
		dst[tag] = e
	}
	for i, s := range st.Sessions {
		if s.Failed {
			continue
		}
		recency := 1.0 / float64(1+i)
		for _, l := range s.Lines {
			if l.Millis >= 5_000 && l.Bytes >= 1_000_000 {
				add(download, l.Tag, 1000*float64(l.Bytes)/float64(l.Millis), recency*min(1, float64(l.Millis)/30000))
			}
			if s.Game == st.Game && l.Source == "stun" && l.Samples >= 3 && (l.RTT > 0 || l.Loss >= 50) {
				quality := max(0.0, 400-float64(l.RTT)-2*float64(l.Jitter)-10*l.Loss)
				add(game, l.Tag, quality, recency*float64(min(10, l.Samples)))
			}
		}
	}
	picks := map[string]string{}
	for scene, table := range map[string]map[string]evidence{"game": game, "download": download} {
		best := 0.0
		for _, n := range st.Nodes {
			if scene == "game" && !n.SupportsUDP {
				continue
			}
			if e := table[n.Tag]; e.weight > 0 && e.sum/e.weight > best {
				best = e.sum / e.weight
				picks[scene] = n.Tag
			}
		}
	}
	return picks
}

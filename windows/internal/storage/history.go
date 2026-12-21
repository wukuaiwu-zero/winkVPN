package storage

import "slices"

// Session contains local statistics only, never connection details.
type Session struct {
	At      int64  `json:"at"`
	Game    string `json:"game"`
	Mode    string `json:"mode"`
	Main    string `json:"main"`
	Bytes   int64  `json:"bytes"`
	Average int64  `json:"average_bps"`
	Failed  bool   `json:"failed"`
	Lines   []Line `json:"lines"`
}

// Line aggregates one tag's active transfer intervals and latest probe window.
type Line struct {
	Tag     string  `json:"tag"`
	Bytes   int64   `json:"bytes"`
	Millis  int64   `json:"millis"`
	Peak    int64   `json:"peak_bps"`
	Source  string  `json:"source,omitempty"`
	Samples int     `json:"samples"`
	RTT     int64   `json:"avg_ms"`
	Jitter  int64   `json:"jitter_ms"`
	Loss    float64 `json:"loss_rate"`
}

func cloneHistory(in []Session) []Session {
	out := slices.Clone(in)
	for i := range out {
		out[i].Lines = slices.Clone(in[i].Lines)
	}
	return out
}

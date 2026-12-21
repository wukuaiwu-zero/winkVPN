package config

import (
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"slices"
	"testing"
)

func TestConsoleSplit(t *testing.T) {
	nodes := sampleNodes()
	sb := filepath.Join("..", "..", ".build-cache", "sing-box")
	if runtime.GOOS == "windows" {
		sb += ".exe"
	}
	for _, tc := range []struct {
		mode, preset, download string
		split, enabled         bool
	}{
		{ModeConsoleOnly, "balanced", nodes[1].Tag, true, true},
		{ModeGlobalRule, "eshop_fast", nodes[1].Tag, true, true},
		{ModeConsoleOnly, "p2p_strict", nodes[1].Tag, true, true},
		{ModeGlobalRule, "global", nodes[1].Tag, true, false},
		{ModeGlobalRule, "balanced", "missing", true, false},
		{ModeDownload, "balanced", nodes[1].Tag, true, false},
		{ModeConsoleOnly, "balanced", nodes[1].Tag, false, false},
	} {
		cfg, err := BuildGatewayConfig(GatewayOptions{Nodes: nodes, SelectedTag: nodes[0].Tag, ConsoleIP: "192.168.1.210", LANIP: "192.168.1.10", EnableTUN: true, Mode: tc.mode, ScenePreset: tc.preset, DownloadTag: tc.download, SplitDownload: tc.split})
		if err != nil {
			t.Fatal(err)
		}
		var data struct {
			Route struct {
				Rules []struct {
					Network, Outbound, Inbound string
					Domain                     []string
					Source                     []string `json:"source_ip_cidr"`
				}
			}
			Outbounds []struct{ Tag, Default string }
		}
		if err := json.Unmarshal(cfg, &data); err != nil {
			t.Fatal(err)
		}
		route, selector := false, false
		for _, rule := range data.Route.Rules {
			if rule.Outbound != "download_proxy" {
				continue
			}
			route = true
			if rule.Network != "tcp" || rule.Inbound != "tun-in" || !slices.Equal(rule.Source, []string{"192.168.1.210/32"}) || !slices.Contains(rule.Domain, "atumn.hac.lp1.d4c.nintendo.net") {
				t.Fatal(rule)
			}
		}
		for _, o := range data.Outbounds {
			if o.Tag == "download_proxy" && o.Default == tc.download {
				selector = true
			}
		}
		if route != tc.enabled || selector != tc.enabled {
			t.Fatal(tc)
		}
		if _, err := os.Stat(sb); err == nil {
			path := filepath.Join(t.TempDir(), "split.json")
			if err := os.WriteFile(path, cfg, 0600); err != nil {
				t.Fatal(err)
			}
			if out, err := exec.Command(sb, "check", "-c", path).CombinedOutput(); err != nil {
				t.Fatalf("%v: %v %s", tc, err, out)
			}
		}
	}
}

package gateway

import (
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestConflictPriorities(t *testing.T) {
	yes := true
	link := LinkStatus{LANForwarding: &yes}
	signals := hostSignals{sdk: true, dnsBusy: true, ics: true, clients: []string{"Clash"}}
	for _, c := range conflicts(signals, link, false, false) {
		if c.Level != "warn" {
			t.Fatal(c)
		}
	}
	signals.activeConsole = true
	if conflicts(signals, link, false, false)[0].Level != "block" || conflicts(signals, link, false, true)[0].Level != "warn" {
		t.Fatal("mode policy")
	}
	if len(conflicts(hostSignals{ownTun: true}, link, true, false)) != 0 {
		t.Fatal("self conflict")
	}
	dir := t.TempDir()
	base := filepath.Join(dir, "resources", "leishenSdk", "datacenter")
	if err := os.MkdirAll(base, 0700); err != nil {
		t.Fatal(err)
	}
	for _, f := range []string{"accing.txt", "acc_trait.json"} {
		if err := os.WriteFile(filepath.Join(base, f), []byte("GateProxy.dll"), 0600); err != nil {
			t.Fatal(err)
		}
	}
	if !consoleMarker(dir, time.Now().Add(time.Second)) || consoleMarker(dir, time.Now().Add(time.Minute)) {
		t.Fatal("freshness")
	}
}

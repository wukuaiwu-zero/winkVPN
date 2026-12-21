package storage

import (
	"os"
	"path/filepath"
	"testing"
)

func TestLegacyAndIsolatedHistory(t *testing.T) {
	dir := t.TempDir()
	raw := []byte(`{"selected_tag":"old","mode":"global_rule","custom_switch_ip":"192.168.10.8","trusted_ips":["192.168.10.2"]}`)
	if err := os.WriteFile(filepath.Join(dir, "settings.json"), raw, 0600); err != nil {
		t.Fatal(err)
	}
	s, err := NewStore(dir)
	if err != nil {
		t.Fatal(err)
	}
	old := s.Get()
	if old.AutoFailover || old.SplitDownload || old.DownloadTag != "" || old.Mode != "global_rule" || old.SelectedTag != "old" || old.ProxyPort <= 0 {
		t.Fatal(old)
	}
	if err := s.Update(func(st *Settings) {
		st.Favorites = []string{"old"}
		st.Sessions = []Session{{Lines: []Line{{Tag: "old", Bytes: 123}}}}
	}); err != nil {
		t.Fatal(err)
	}
	cp := s.Get()
	cp.Favorites[0] = "mutated"
	cp.Sessions[0].Lines[0].Tag = "mutated"
	for _, st := range []Settings{s.Get(), readBack(t, dir)} {
		if st.Favorites[0] != "old" || st.Sessions[0].Lines[0].Tag != "old" || st.CustomSwitchIP != old.CustomSwitchIP || st.TrustedIPs[0] != old.TrustedIPs[0] {
			t.Fatal(st)
		}
	}
}
func readBack(t *testing.T, dir string) Settings {
	t.Helper()
	s, err := NewStore(dir)
	if err != nil {
		t.Fatal(err)
	}
	return s.Get()
}

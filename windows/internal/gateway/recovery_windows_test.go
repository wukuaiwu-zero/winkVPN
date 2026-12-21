package gateway

import (
	"encoding/json"
	"golang.org/x/sys/windows"
	"net"
	"os"
	"path/filepath"
	"testing"
)

func TestJournalIdentityAndPersistence(t *testing.T) {
	n := net.Interface{Index: 12, Name: "LAN", HardwareAddr: net.HardwareAddr{2, 3, 4, 5, 6, 7}}
	j := journal{Version: 1, Owner: uint32(os.Getpid()), Index: 12, LUID: 100, Name: n.Name, MAC: n.HardwareAddr.String()}
	row := windows.MibIpInterfaceRow{InterfaceIndex: 12, InterfaceLuid: 100}
	if !j.valid() || !j.matches(&n, &row) {
		t.Fatal(j)
	}
	n.Index = 22
	if j.matches(&n, &row) {
		t.Fatal("recycled index")
	}
	r := windows.MibIpForwardRow2{InterfaceIndex: 14, InterfaceLuid: 22, Protocol: windows.MIB_IPPROTO_NETMGMT}
	r.DestinationPrefix.Prefix.Family = windows.AF_INET
	r.NextHop.Family = windows.AF_INET
	dir := t.TempDir()
	m := Manager{statePath: filepath.Join(dir, "gateway-state.json"), record: &j, tunRoutes: []windows.MibIpForwardRow2{r}}
	if err := m.persistLocked(); err != nil {
		t.Fatal(err)
	}
	data, _ := os.ReadFile(m.statePath)
	var copy journal
	if err := json.Unmarshal(data, &copy); err != nil || !copy.valid() || !sameTunRoute(r, copy.Routes[0]) {
		t.Fatal("route journal", err)
	}
	copy.Routes[0].InterfaceLuid = j.LUID
	if copy.valid() {
		t.Fatal("physical route accepted")
	}
	if note := NewManager().Recover(dir, ""); note == "" {
		t.Fatal("should defer live owner's snapshot")
	}
	if _, err := os.Stat(m.statePath); err != nil {
		t.Fatal(err)
	}
}
func TestFirewallScope(t *testing.T) {
	specs := ruleSet("app", "core", 17890, 17891, true, true)
	if len(specs) != 2 || specs[1].App != "core" || specs[1].Port != 17891 || specs[1].Protocol != 6 {
		t.Fatal(specs)
	}
	if len(ruleSet("app", "core", 17890, 17891, false, false)) != 1 || len(ruleSet("app", "core", 17890, 17891, false, true)) != 3 {
		t.Fatal("dns")
	}
}

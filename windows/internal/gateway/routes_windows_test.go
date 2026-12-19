package gateway

import (
	"testing"

	"golang.org/x/sys/windows"
)

func TestOnlySessionTunRoutesAreEligibleForCleanup(t *testing.T) {
	tun := windows.MibIpForwardRow2{InterfaceIndex: 31, InterfaceLuid: 123, Protocol: windows.MIB_IPPROTO_NETMGMT}
	lan, otherVPN, local, reused := tun, tun, tun, tun
	lan.InterfaceIndex, lan.InterfaceLuid = 15, 456
	otherVPN.InterfaceIndex, otherVPN.InterfaceLuid = 32, 789
	local.Protocol = windows.MIB_IPPROTO_LOCAL
	reused.InterfaceLuid = 999
	rows := []windows.MibIpForwardRow2{lan, otherVPN, tun, local}
	saved := managedTunRoutes(31, rows)
	if len(saved) != 1 || !sameTunRoute(saved[0], tun) {
		t.Fatal("expected only WinkTun's managed route")
	}
	for _, row := range []windows.MibIpForwardRow2{lan, otherVPN, local, reused} {
		if sameTunRoute(saved[0], row) {
			t.Fatalf("unrelated route would be removed: %+v", row)
		}
	}
}

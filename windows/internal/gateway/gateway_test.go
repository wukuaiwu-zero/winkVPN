package gateway

import "testing"

func TestSwitchAddresses(t *testing.T) {
	for _, c := range []struct{ pc, mask, router, want string }{
		{"192.168.1.2", "255.255.255.0", "192.168.1.1", "192.168.1.210"},
		{"192.168.1.210", "255.255.255.0", "192.168.1.211", "192.168.1.212"},
		{"10.0.0.66", "255.255.255.192", "10.0.0.65", "10.0.0.126"},
		{"10.0.0.2", "255.255.255.252", "10.0.0.1", ""},
		{"10.0.0.2", "255.0.255.0", "10.0.0.1", ""},
	} {
		if got := SuggestSwitchIP(c.pc, c.mask, c.router); got != c.want {
			t.Errorf("%+v got %q", c, got)
		}
	}
	info := NetInfo{PCIP: "192.168.1.3", SubnetMask: "255.255.255.128", RouterGateway: "192.168.1.1"}
	for _, bad := range []string{"", "192.168.1.0", "192.168.1.127", "192.168.1.3", "192.168.1.1", "192.168.1.210", "::1"} {
		if ValidSwitchIP(bad, info) {
			t.Errorf("invalid IP accepted: %q", bad)
		}
	}
	if !ValidSwitchIP("192.168.1.55", info) {
		t.Fatal("valid address rejected")
	}
}

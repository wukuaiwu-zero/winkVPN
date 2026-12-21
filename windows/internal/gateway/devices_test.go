package gateway

import "testing"

func TestDeviceHints(t *testing.T) {
	info := NetInfo{PCIP: "192.168.1.2", SubnetMask: "255.255.255.0", RouterGateway: "192.168.1.1"}
	rows := []Device{{IP: "192.168.1.9", MAC: "02-12-34-56-78-90"}, {IP: "192.168.1.8", MAC: "98:b6:e9:aa:bb:cc"}}
	for _, ip := range []string{info.PCIP, info.RouterGateway, "10.0.0.5", "192.168.1.8", "192.168.1.255"} {
		rows = append(rows, Device{IP: ip, MAC: rows[1].MAC})
	}
	got := knownDevices(rows, info, "192.168.1.8", "")
	if len(got) != 2 || !got[0].Nintendo || !got[0].Selected || got[1].Nintendo {
		t.Fatal(got)
	}
	got = knownDevices(rows, info, "", "02:12:34:56:78:90")
	if !got[0].Remembered || got[0].Selected {
		t.Fatal(got)
	}
}

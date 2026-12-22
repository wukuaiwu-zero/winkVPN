package gateway

import (
	"errors"
	"net"
	"sort"
	"strings"
)

// ResolveConsole only follows a hardware address previously confirmed on this PC.
// Stale neighbor rows commonly survive DHCP changes. They cannot trigger a move.
func ResolveConsole(devices []Device, saved, mac string) (ip string, online bool, err error) {
	if mac == "" {
		return saved, false, nil
	}
	conflict := false
	for _, d := range devices {
		if !d.Recent {
			continue
		}
		if !strings.EqualFold(d.MAC, mac) {
			conflict = conflict || d.IP == saved
			continue
		}
		if ip != "" && ip != d.IP {
			return saved, false, errors.New("主机 MAC 对应多个活跃地址，请重新确认")
		}
		ip = d.IP
	}
	if conflict && (ip == "" || ip == saved) {
		return saved, false, errors.New("原主机地址已由其他设备使用，请在电脑重新确认")
	}
	if ip == "" {
		return saved, false, nil
	}
	return ip, true, nil
}

// Device is an address Windows has recently observed, not proof of a console.
type Device struct {
	IP         string `json:"ip"`
	MAC        string `json:"mac"`
	Vendor     string `json:"vendor,omitempty"`
	Nintendo   bool   `json:"is_nintendo"`
	Selected   bool   `json:"selected"`
	Remembered bool   `json:"remembered"`
	Recent     bool   `json:"recent"`
}

// Subset of Nintendo Co.,Ltd assignments in https://standards-oui.ieee.org/oui/oui.csv.
// This is only a hint. USB NICs and locally administered addresses may differ.
const nintendoOUI = " 0009BF 001656 0017AB 00191D 0019FD 001AE9 001B7A 001BEA 001CBE 001DBC 001E35 001EA9 001F32 001FC5 002147 0021BD 00224C 0022AA 0022D7 002331 0023CC 00241E 002444 0024F3 0025A0 002659 002709 0403D6 08F78C 182A7B 1C4586 200BCF 201C3A 28CF51 2C10C1 3089EC 342FBD 34AF2C 387035 38C6CE 3CA9AB 4044F7 40D28A 40F407 483177 48A5E7 48F1EB 4C306A 50236D 582F40 58B03E 58BDA3 5C0CE6 5C521E 601AC7 606BFF 64B5C6 702C09 7048F7 70F088 748469 74F9CA 7820A5 78818C 78A2A0 7CBB8A 80D2E5 84C065 8C56C5 8CCDE8 904528 9458CB 948E6D 98415C 98B6E9 98E255 98E8FA 9CE635 A438CC A45C27 A4C0E1 A4C1E8 ACFAE4 B86870 B87826 B88AEC B8AE6E BC744B BC89A6 BC9EBB BCCE25 C0A4CF C84805 C89143 CC5B31 CC9E00 CCFB65 D05509 D4F057 D86B83 D86BF7 DC68EB DCCD18 E00C7F E0E751 E0EFBF E0F6B5 E84ECE E8A0CD E8DA20 ECC40D "

func knownDevices(rows []Device, info NetInfo, selected, remembered string) []Device {
	seen := make(map[string]bool)
	var result []Device
	for _, d := range rows {
		mac, err := net.ParseMAC(d.MAC)
		if err != nil || len(mac) != 6 || mac[0]&1 != 0 || mac.String() == "00:00:00:00:00:00" || !ValidSwitchIP(d.IP, info) || seen[d.IP] {
			continue
		}
		d.MAC = strings.ToUpper(mac.String())
		if d.MAC == strings.ReplaceAll(strings.ToUpper(info.MAC), "-", ":") {
			continue
		}
		seen[d.IP] = true
		d.Nintendo = strings.Contains(nintendoOUI, " "+strings.ReplaceAll(d.MAC[:8], ":", "")+" ")
		if d.Nintendo {
			d.Vendor = "Nintendo"
		}
		d.Selected = d.IP == selected
		d.Remembered = d.MAC == remembered
		result = append(result, d)
	}
	sort.SliceStable(result, func(i, j int) bool {
		a, b := result[i], result[j]
		if a.Remembered != b.Remembered {
			return a.Remembered
		}
		if a.Nintendo != b.Nintendo {
			return a.Nintendo
		}
		return a.Recent && !b.Recent
	})
	return result
}

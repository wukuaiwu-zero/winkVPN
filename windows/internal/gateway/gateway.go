package gateway

import (
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"runtime"
)

// ErrCoreExited indicates that the sing-box process exited before WinkTun became ready.
var ErrCoreExited = errors.New("sing-box 进程已提前退出")

// ProbeDNSBind checks whether both UDP and TCP port 53 can be bound on the given IPv4 address.
func ProbeDNSBind(ip string) error {
	// Windows may allow a more specific bind over SharedAccess's wildcard
	// listener. Avoid sharing port 53 when delivery would be ambiguous.
	if runtime.GOOS == "windows" && ip != "0.0.0.0" {
		if err := probeDNSAddress("0.0.0.0"); err != nil {
			return err
		}
	}
	return probeDNSAddress(ip)
}

func probeDNSAddress(ip string) error {
	addr := net.JoinHostPort(ip, "53")
	pc, err := net.ListenPacket("udp4", addr)
	if err != nil {
		return err
	}
	_ = pc.Close()

	ln, err := net.Listen("tcp4", addr)
	if err != nil {
		return err
	}
	_ = ln.Close()
	return nil
}

// NetInfo describes the local host's LAN configuration for Switch & mobile remote setup.
type NetInfo struct {
	InterfaceName  string `json:"interface_name"`
	InterfaceIndex int    `json:"interface_index"`
	PCIP           string `json:"pc_ip"`
	SubnetMask     string `json:"subnet_mask"`
	RouterGateway  string `json:"router_gateway"`
	MAC            string `json:"mac"`
	SuggestedNSIP  string `json:"suggested_ns_ip"`
	IsAdmin        bool   `json:"is_admin"`
	Platform       string `json:"platform"`
}

// LinkStatus reports live observations even when NetInfo is pinned to the
// addresses used to start the current session. A missing pointer means unknown.
type LinkStatus struct {
	RouteInterface string `json:"route_interface,omitempty"`
	LANReady       bool   `json:"lan_ready"`
	AddressValid   bool   `json:"address_valid"`
	LANForwarding  *bool  `json:"lan_forwarding,omitempty"`
	TunForwarding  *bool  `json:"tun_forwarding,omitempty"`
	OtherRoute     string `json:"other_route,omitempty"`
}

func InspectLink(info NetInfo, checkTUN bool) LinkStatus {
	link := LinkStatus{AddressValid: ValidSwitchIP(info.SuggestedNSIP, info)}
	iface, err := net.InterfaceByIndex(info.InterfaceIndex)
	if err == nil && iface.Name == info.InterfaceName && iface.Flags&net.FlagUp != 0 {
		addrs, _ := iface.Addrs()
		for _, a := range addrs {
			if ip, ok := a.(*net.IPNet); ok && ip.IP.String() == info.PCIP && FormatMask(ip.Mask) == info.SubnetMask {
				link.LANReady = true
				break
			}
		}
	}
	inspectRouting(&link, info.InterfaceIndex, checkTUN)
	return link
}

// hostRange returns the usable IPv4 host interval, excluding network and broadcast.
func hostRange(pcIP, maskStr string) (uint32, uint32, bool) {
	ip := net.ParseIP(pcIP).To4()
	mask := net.IPMask(net.ParseIP(maskStr).To4())
	ones, bits := mask.Size()
	if ip == nil || bits != 32 || ones < 1 || ones > 30 {
		return 0, 0, false
	}
	base := binary.BigEndian.Uint32(ip.Mask(mask))
	return base + 1, (base | ^binary.BigEndian.Uint32(mask)) - 1, true
}

func ValidSwitchIP(ip string, info NetInfo) bool {
	low, high, ok := hostRange(info.PCIP, info.SubnetMask)
	addr := net.ParseIP(ip).To4()
	if !ok || addr == nil || addr.String() != ip || ip == info.PCIP || ip == info.RouterGateway {
		return false
	}
	v := binary.BigEndian.Uint32(addr)
	return v >= low && v <= high
}

// SuggestSwitchIP cannot check DHCP leases. Ask the user to reserve the address.
func SuggestSwitchIP(pcIP, maskStr, routerIP string) string {
	low, high, ok := hostRange(pcIP, maskStr)
	if !ok {
		return ""
	}
	ip := net.ParseIP(pcIP).To4()
	ip[3] = 210
	candidate := binary.BigEndian.Uint32(ip)
	if candidate > high || candidate < low {
		candidate = high
	}
	for i := 0; i < 3; i++ {
		binary.BigEndian.PutUint32(ip, candidate)
		if ip.String() != pcIP && ip.String() != routerIP {
			return ip.String()
		}
		if candidate == high {
			candidate = low
		} else {
			candidate++
		}
	}
	return ""
}

// FormatMask converts a 4-byte net.IPMask to dotted decimal notation (e.g., 255.255.255.0).
func FormatMask(mask net.IPMask) string {
	if len(mask) != 4 {
		return "255.255.255.0"
	}
	return fmt.Sprintf("%d.%d.%d.%d", mask[0], mask[1], mask[2], mask[3])
}

package gateway

import (
	"errors"
	"fmt"
	"net"
)

// ErrCoreExited indicates that the sing-box process exited before WinkTun became ready.
var ErrCoreExited = errors.New("sing-box 进程已提前退出")

// ProbeDNSBind checks whether both UDP and TCP port 53 can be bound on the given IPv4 address.
func ProbeDNSBind(ip string) error {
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

// SuggestSwitchIP picks a sensible static IP in the same /24 (or host subnet) that doesn't collide with PC or router.
func SuggestSwitchIP(pcIP, maskStr, routerIP string) string {
	ip := net.ParseIP(pcIP).To4()
	if ip == nil {
		return ""
	}
	candidates := []byte{210, 211, 212, 220, 188}
	for _, last := range candidates {
		cand := net.IPv4(ip[0], ip[1], ip[2], last).String()
		if cand != pcIP && cand != routerIP {
			return cand
		}
	}
	return fmt.Sprintf("%d.%d.%d.209", ip[0], ip[1], ip[2])
}

// FormatMask converts a 4-byte net.IPMask to dotted decimal notation (e.g., 255.255.255.0).
func FormatMask(mask net.IPMask) string {
	if len(mask) != 4 {
		return "255.255.255.0"
	}
	return fmt.Sprintf("%d.%d.%d.%d", mask[0], mask[1], mask[2], mask[3])
}

//go:build !windows

package gateway

import (
	"context"
	"fmt"
	"net"
	"runtime"
	"strings"
)

// Manager provides non-Windows LAN inspection and stubbed gateway lifecycle for macOS/Linux dev mode.
type Manager struct{}

func inspectRouting(*LinkStatus, int, bool) {}

func NewManager() *Manager {
	return &Manager{}
}

func IsAdmin() bool {
	return false
}

func RelaunchAsAdmin(extraArgs string) error {
	return fmt.Errorf("仅支持在 Windows 上自动提权")
}

func (m *Manager) InspectLAN() (NetInfo, error) {
	info := NetInfo{
		IsAdmin:  false,
		Platform: runtime.GOOS,
	}
	ifaces, err := net.Interfaces()
	if err != nil {
		return info, err
	}
	for _, iface := range ifaces {
		if iface.Flags&net.FlagUp == 0 || iface.Flags&net.FlagLoopback != 0 {
			continue
		}
		addrs, err := iface.Addrs()
		if err != nil {
			continue
		}
		for _, a := range addrs {
			ipNet, ok := a.(*net.IPNet)
			if !ok {
				continue
			}
			ip4 := ipNet.IP.To4()
			if ip4 == nil || ip4.IsLinkLocalUnicast() {
				continue
			}
			return NetInfo{
				InterfaceName:  iface.Name,
				InterfaceIndex: iface.Index,
				PCIP:           ip4.String(),
				SubnetMask:     FormatMask(ipNet.Mask),
				RouterGateway:  "",
				MAC:            strings.ToUpper(iface.HardwareAddr.String()),
				SuggestedNSIP:  SuggestSwitchIP(ip4.String(), FormatMask(ipNet.Mask), ""),
				IsAdmin:        false,
				Platform:       runtime.GOOS,
			}, nil
		}
	}
	return info, nil
}

func (m *Manager) PrepareBeforeStart(ifIndex int, httpPort int) error {
	return nil
}

func (m *Manager) EnableTunForwarding(isAlive func() bool) error {
	return nil
}

func (m *Manager) Cleanup() error { return nil }

func RepairLogonLimit() error { return nil }

func SafeToSleep() bool { return false }

func IsAutoStartEnabled() bool {
	return false
}

func SetAutoStart(enabled bool) error {
	return fmt.Errorf("仅支持在 Windows 上配置开机自启")
}

func PowerControl(action string) error {
	return fmt.Errorf("仅支持在 Windows 上执行电源控制")
}

// Recover is a no-op on hosts without Windows gateway state.
func (m *Manager) Recover(dir, core string) string { return "" }

// Firewall is unavailable outside Windows.
func (m *Manager) Firewall(context.Context, int, int, bool, bool, bool) (int, error) {
	return 0, fmt.Errorf("仅 Windows 支持")
}

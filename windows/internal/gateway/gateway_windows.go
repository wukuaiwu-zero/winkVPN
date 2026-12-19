//go:build windows

package gateway

import (
	"fmt"
	"net"
	"os"
	"os/exec"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi = windows.NewLazySystemDLL("iphlpapi.dll")
	procGetBest = modIphlpapi.NewProc("GetBestRoute")

	modPowrprof        = windows.NewLazySystemDLL("powrprof.dll")
	procSetSuspendStat = modPowrprof.NewProc("SetSuspendState")
)

type mibIPForwardRow struct {
	DwForwardDest      uint32
	DwForwardMask      uint32
	DwForwardPolicy    uint32
	DwForwardNextHop   uint32
	DwForwardIfIndex   uint32
	DwForwardType      uint32
	DwForwardProto     uint32
	DwForwardAge       uint32
	DwForwardNextHopAS uint32
	DwForwardMetric1   uint32
	DwForwardMetric2   uint32
	DwForwardMetric3   uint32
	DwForwardMetric4   uint32
	DwForwardMetric5   uint32
}

// Manager controls Windows IP forwarding, firewall rules, elevation, Task Scheduler autostart, and power.
type Manager struct {
	mu             sync.Mutex
	enabledIfIndex int
	rulesEnsured   bool
}

func NewManager() *Manager {
	return &Manager{}
}

// IsAdmin checks whether the current process is running elevated.
func IsAdmin() bool {
	return windows.GetCurrentProcessToken().IsElevated()
}

// RelaunchAsAdmin triggers a UAC elevation prompt to restart the current executable.
func RelaunchAsAdmin(extraArgs string) error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	verbPtr, _ := windows.UTF16PtrFromString("runas")
	exePtr, _ := windows.UTF16PtrFromString(exe)
	argsPtr, _ := windows.UTF16PtrFromString(extraArgs)
	return windows.ShellExecute(0, verbPtr, exePtr, argsPtr, nil, windows.SW_SHOWNORMAL)
}

// InspectLAN returns the active LAN adapter's IP, subnet mask, router gateway, MAC, and suggested Switch IP.
func (m *Manager) InspectLAN() (NetInfo, error) {
	info := NetInfo{
		IsAdmin:  IsAdmin(),
		Platform: "windows",
	}

	bestIdx, gwIP := getBestInterface()

	ifaces, err := net.Interfaces()
	if err != nil {
		return info, err
	}

	var fallback *NetInfo
	for _, iface := range ifaces {
		if iface.Flags&net.FlagUp == 0 || iface.Flags&net.FlagLoopback != 0 {
			continue
		}
		lowerName := strings.ToLower(iface.Name)
		if strings.Contains(lowerName, "winktun") || strings.Contains(lowerName, "vmware") ||
			strings.Contains(lowerName, "virtualbox") || strings.Contains(lowerName, "vethernet") {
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
			cand := NetInfo{
				InterfaceName:  iface.Name,
				InterfaceIndex: iface.Index,
				PCIP:           ip4.String(),
				SubnetMask:     FormatMask(ipNet.Mask),
				RouterGateway:  gwIP,
				MAC:            strings.ToUpper(iface.HardwareAddr.String()),
				SuggestedNSIP:  SuggestSwitchIP(ip4.String(), FormatMask(ipNet.Mask), gwIP),
				IsAdmin:        info.IsAdmin,
				Platform:       "windows",
			}
			if bestIdx > 0 && iface.Index == bestIdx {
				return cand, nil
			}
			if fallback == nil {
				cp := cand
				fallback = &cp
			}
		}
	}
	if fallback != nil {
		return *fallback, nil
	}
	return info, fmt.Errorf("未检测到可用局域网网卡")
}

func getBestInterface() (int, string) {
	var row mibIPForwardRow
	// 8.8.8.8 in network byte order
	dest := uint32(0x08080808)
	r1, _, _ := procGetBest.Call(uintptr(dest), 0, uintptr(unsafe.Pointer(&row)))
	if r1 != 0 {
		return 0, ""
	}
	nhBytes := (*[4]byte)(unsafe.Pointer(&row.DwForwardNextHop))
	gw := net.IPv4(nhBytes[0], nhBytes[1], nhBytes[2], nhBytes[3]).String()
	if gw == "0.0.0.0" {
		gw = ""
	}
	return int(row.DwForwardIfIndex), gw
}

// PrepareBeforeStart ensures Windows Firewall rules and enables IPv4 forwarding on the LAN NIC.
func (m *Manager) PrepareBeforeStart(ifIndex int, httpPort int) error {
	if !IsAdmin() {
		return fmt.Errorf("开启 Switch 透明网关需要管理员权限，请右键以管理员身份运行 WinkVPN")
	}

	m.mu.Lock()
	defer m.mu.Unlock()

	if !m.rulesEnsured {
		ensureFirewallRule("WinkVPN-Web-TCP", "TCP", httpPort)
		ensureFirewallRule("WinkVPN-DNS-UDP", "UDP", 53)
		ensureFirewallRule("WinkVPN-DNS-TCP", "TCP", 53)
		m.rulesEnsured = true
	}

	if ifIndex > 0 {
		// Do not disable forwarding on exit if it was already enabled.
		row := windows.MibIpInterfaceRow{Family: windows.AF_INET, InterfaceIndex: uint32(ifIndex)}
		if err := windows.GetIpInterfaceEntry(&row); err != nil {
			return fmt.Errorf("无法读取网卡转发状态: %w", err)
		}
		if row.ForwardingEnabled != 0 {
			return nil
		}
		if err := setIPv4Forwarding(ifIndex, true); err != nil {
			return fmt.Errorf("开启物理网卡 IP 转发失败: %w", err)
		}
		m.enabledIfIndex = ifIndex
	}
	return nil
}

// EnableTunForwarding waits briefly for WinkTun to appear and enables IPv4 forwarding on it.
// If isAlive returns false before WinkTun is ready, ErrCoreExited is returned immediately.
func (m *Manager) EnableTunForwarding(isAlive func() bool) error {
	deadline := time.Now().Add(8 * time.Second)
	for time.Now().Before(deadline) {
		if isAlive != nil && !isAlive() {
			return ErrCoreExited
		}
		iface, err := net.InterfaceByName("WinkTun")
		if err == nil && iface != nil {
			// Pause briefly to catch immediate post-TUN inbound crashes (e.g. dns-in bind failure).
			time.Sleep(250 * time.Millisecond)
			if isAlive != nil && !isAlive() {
				return ErrCoreExited
			}
			if err := setIPv4Forwarding(iface.Index, true); err != nil {
				if isAlive != nil && !isAlive() {
					return ErrCoreExited
				}
				return fmt.Errorf("开启 WinkTun 转发失败: %w", err)
			}
			return nil
		}
		time.Sleep(200 * time.Millisecond)
	}
	if isAlive != nil && !isAlive() {
		return ErrCoreExited
	}
	return fmt.Errorf("等待 WinkTun 虚拟网卡就绪超时")
}

// Cleanup disables forwarding only on a physical NIC we enabled.
func (m *Manager) Cleanup() {
	m.mu.Lock()
	idx := m.enabledIfIndex
	m.enabledIfIndex = 0
	m.mu.Unlock()

	if idx > 0 {
		_ = setIPv4Forwarding(idx, false)
	}
}

func setIPv4Forwarding(ifIndex int, enabled bool) error {
	state := "disabled"
	if enabled {
		state = "enabled"
	}
	cmd := exec.Command("netsh", "interface", "ipv4", "set", "interface",
		strconv.Itoa(ifIndex), "forwarding="+state, "store=active")
	hideCmd(cmd)
	if out, err := cmd.CombinedOutput(); err != nil {
		return fmt.Errorf("%w: %s", err, strings.TrimSpace(string(out)))
	}
	return nil
}

func ensureFirewallRule(name, proto string, port int) {
	del := exec.Command("netsh", "advfirewall", "firewall", "delete", "rule", "name="+name)
	hideCmd(del)
	_ = del.Run()

	add := exec.Command("netsh", "advfirewall", "firewall", "add", "rule",
		"name="+name, "dir=in", "action=allow", "remoteip=localsubnet", "protocol="+proto, "localport="+strconv.Itoa(port))
	hideCmd(add)
	_ = add.Run()
}

// IsAutoStartEnabled checks whether the WinkVPN elevated logon task exists.
func IsAutoStartEnabled() bool {
	cmd := exec.Command("schtasks", "/Query", "/TN", "WinkVPN")
	hideCmd(cmd)
	return cmd.Run() == nil
}

// SetAutoStart creates or deletes an elevated Task Scheduler logon entry (no UAC popup at boot).
func SetAutoStart(enabled bool) error {
	if !IsAdmin() {
		return fmt.Errorf("设置开机自启需要管理员权限")
	}
	if !enabled {
		cmd := exec.Command("schtasks", "/Delete", "/TN", "WinkVPN", "/F")
		hideCmd(cmd)
		if out, err := cmd.CombinedOutput(); err != nil {
			// Ignore if task didn't exist.
			if IsAutoStartEnabled() {
				return fmt.Errorf("关闭开机自启失败: %w (%s)", err, strings.TrimSpace(string(out)))
			}
		}
		return nil
	}

	exe, err := os.Executable()
	if err != nil {
		return err
	}
	tr := fmt.Sprintf(`"%s" --minimized`, exe)
	cmd := exec.Command("schtasks", "/Create", "/TN", "WinkVPN", "/TR", tr,
		"/SC", "ONLOGON", "/RL", "HIGHEST", "/F")
	hideCmd(cmd)
	if out, err := cmd.CombinedOutput(); err != nil {
		return fmt.Errorf("创建开机自启计划任务失败: %w (%s)", err, strings.TrimSpace(string(out)))
	}
	return nil
}

// PowerControl executes remote sleep/shutdown actions triggered from the phone UI.
func PowerControl(action string) error {
	switch action {
	case "sleep":
		go func() {
			time.Sleep(500 * time.Millisecond)
			_, _, _ = procSetSuspendStat.Call(0, 0, 0)
		}()
		return nil
	case "shutdown":
		cmd := exec.Command("shutdown", "/s", "/t", "60", "/c", "WinkVPN 手机端发起：电脑将在 60 秒后关机")
		hideCmd(cmd)
		return cmd.Run()
	case "cancel-shutdown":
		cmd := exec.Command("shutdown", "/a")
		hideCmd(cmd)
		return cmd.Run()
	default:
		return fmt.Errorf("未知电源操作: %s", action)
	}
}

func hideCmd(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{
		HideWindow:    true,
		CreationFlags: 0x08000000,
	}
}

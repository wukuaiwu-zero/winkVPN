//go:build windows

package gateway

import (
	"errors"
	"fmt"
	"log"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi     = windows.NewLazySystemDLL("iphlpapi.dll")
	procGetBest     = modIphlpapi.NewProc("GetBestRoute")
	procDeleteRoute = modIphlpapi.NewProc("DeleteIpForwardEntry2")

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
	mu         sync.Mutex
	enabledLAN uint64
	tunRoutes  []windows.MibIpForwardRow2
	record     *journal
	statePath  string
	corePath   string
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

	bestIdx := getBestInterface()
	routers := lanRouters()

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
		if len(iface.HardwareAddr) == 0 || iface.Flags&net.FlagPointToPoint != 0 ||
			strings.Contains(lowerName, "winktun") || strings.Contains(lowerName, "vmware") ||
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
			gwIP := routers[iface.Index]
			if gwIP != "" && !ipNet.Contains(net.ParseIP(gwIP)) {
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
			if fallback == nil || (fallback.RouterGateway == "" && gwIP != "") {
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

// A tunnel can own the public route. Do not use its next hop as the LAN
// router, or hand out that router's IP as a suggested console address.
func lanRouters() map[int]string {
	var table *windows.MibIpForwardTable2
	if err := windows.GetIpForwardTable2(windows.AF_INET, &table); err != nil {
		return nil
	}
	defer windows.FreeMibTable(unsafe.Pointer(table))
	routers := make(map[int]string)
	for _, row := range table.Rows() {
		if row.DestinationPrefix.PrefixLength != 0 || row.NextHop.Family != windows.AF_INET {
			continue
		}
		hop := (*windows.RawSockaddrInet4)(unsafe.Pointer(&row.NextHop))
		ip := net.IP(hop.Addr[:])
		if !ip.IsUnspecified() {
			routers[int(row.InterfaceIndex)] = ip.String()
		}
	}
	return routers
}

func inspectRouting(link *LinkStatus, index int, checkTUN bool) {
	forwarding := func(i int) *bool {
		row := windows.MibIpInterfaceRow{Family: windows.AF_INET, InterfaceIndex: uint32(i)}
		if i <= 0 || windows.GetIpInterfaceEntry(&row) != nil {
			return nil
		}
		on := row.ForwardingEnabled != 0
		return &on
	}
	link.LANForwarding = forwarding(index)
	if checkTUN {
		off := false
		link.TunForwarding = &off
		if tun, err := net.InterfaceByName("WinkTun"); err == nil && tun.Flags&net.FlagUp != 0 {
			link.TunForwarding = forwarding(tun.Index)
		}
	}
	if best := getBestInterface(); best > 0 {
		if adapter, err := net.InterfaceByIndex(best); err == nil {
			link.RouteInterface = adapter.Name
			if (checkTUN && adapter.Name != "WinkTun") || (!checkTUN && best != index) {
				link.OtherRoute = adapter.Name
			}
		}
	}
}

func getBestInterface() int {
	var row mibIPForwardRow
	// 8.8.8.8 in network byte order
	dest := uint32(0x08080808)
	r1, _, _ := procGetBest.Call(uintptr(dest), 0, uintptr(unsafe.Pointer(&row)))
	if r1 != 0 {
		return 0
	}
	return int(row.DwForwardIfIndex)
}

// PrepareBeforeStart records and enables IPv4 forwarding on the LAN NIC.
func (m *Manager) PrepareBeforeStart(ifIndex int, httpPort int) error {
	if !IsAdmin() {
		return fmt.Errorf("开启 Switch 透明网关需要管理员权限，请右键以管理员身份运行 WinkVPN")
	}

	m.mu.Lock()
	defer m.mu.Unlock()

	if iface, err := net.InterfaceByName("WinkTun"); err == nil && iface != nil {
		return fmt.Errorf("WinkTun 已存在，请先退出其他 WinkVPN 实例")
	}

	if _, err := os.Stat(m.statePath); !errors.Is(err, os.ErrNotExist) || m.statePath == "" {
		return errors.New("上次网关状态尚未确认，请查看连接诊断并以管理员身份重启")
	}

	if ifIndex > 0 {
		// Do not disable forwarding on exit if it was already enabled.
		row := windows.MibIpInterfaceRow{Family: windows.AF_INET, InterfaceIndex: uint32(ifIndex)}
		if err := windows.GetIpInterfaceEntry(&row); err != nil {
			return fmt.Errorf("无法读取网卡转发状态: %w", err)
		}
		n, err := net.InterfaceByIndex(ifIndex)
		if err != nil {
			return err
		}
		m.record = &journal{Version: 1, Owner: uint32(os.Getpid()), Index: ifIndex, LUID: row.InterfaceLuid, Name: n.Name, MAC: n.HardwareAddr.String(), SharingBefore: sharingEnabled(), ForwardingBefore: row.ForwardingEnabled != 0}
		if err := m.persistLocked(); err != nil {
			m.record = nil
			return fmt.Errorf("保存网络恢复记录失败: %w", err)
		}
		if row.ForwardingEnabled != 0 {
			return nil
		}
		m.enabledLAN = row.InterfaceLuid
		if err := setIPv4Forwarding(ifIndex, true); err != nil {
			return errors.Join(fmt.Errorf("开启物理网卡 IP 转发失败: %w", err), m.cleanupLocked())
		}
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
			routes, err := captureTunRoutes(iface.Index)
			if err != nil {
				return fmt.Errorf("记录 WinkTun 路由失败: %w", err)
			}
			m.mu.Lock()
			m.tunRoutes = routes
			persistErr := m.persistLocked()
			m.mu.Unlock()
			if persistErr != nil {
				return fmt.Errorf("保存 WinkTun 路由失败: %w", persistErr)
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

func captureTunRoutes(index int) ([]windows.MibIpForwardRow2, error) {
	var table *windows.MibIpForwardTable2
	if err := windows.GetIpForwardTable2(windows.AF_INET, &table); err != nil {
		return nil, err
	}
	defer windows.FreeMibTable(unsafe.Pointer(table))
	return managedTunRoutes(index, table.Rows()), nil
}

func managedTunRoutes(index int, rows []windows.MibIpForwardRow2) []windows.MibIpForwardRow2 {
	var routes []windows.MibIpForwardRow2
	for _, row := range rows {
		if row.InterfaceIndex == uint32(index) && row.InterfaceLuid != 0 && row.Protocol == windows.MIB_IPPROTO_NETMGMT {
			routes = append(routes, row)
		}
	}
	return routes
}

// sing-box normally removes the entire adapter. Only remove leftover routes
// recorded on the new interface, never routes on a reused interface index.
func removeTunRoute(route windows.MibIpForwardRow2) error {
	current := route
	if err := windows.GetIpForwardEntry2(&current); err != nil {
		if errors.Is(err, windows.ERROR_NOT_FOUND) || errors.Is(err, windows.ERROR_FILE_NOT_FOUND) {
			return nil
		}
		return err
	}
	if !sameTunRoute(route, current) {
		return nil
	}
	code, _, _ := procDeleteRoute.Call(uintptr(unsafe.Pointer(&current)))
	if code != 0 && syscall.Errno(code) != windows.ERROR_NOT_FOUND {
		return syscall.Errno(code)
	}
	return nil
}

func sameTunRoute(saved, current windows.MibIpForwardRow2) bool {
	return saved.InterfaceLuid != 0 && current.InterfaceLuid == saved.InterfaceLuid &&
		current.InterfaceIndex == saved.InterfaceIndex &&
		current.Protocol == windows.MIB_IPPROTO_NETMGMT && current.Metric == saved.Metric && current.Origin == saved.Origin &&
		current.DestinationPrefix == saved.DestinationPrefix && current.NextHop == saved.NextHop
}

func (m *Manager) Cleanup() error {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.cleanupLocked()
}

func (m *Manager) cleanupLocked() error {
	var result error
	if len(m.tunRoutes) > 0 {
		if iface, err := net.InterfaceByName("WinkTun"); err == nil && iface.Index == int(m.tunRoutes[0].InterfaceIndex) {
			for _, route := range m.tunRoutes {
				if err := removeTunRoute(route); err != nil {
					result = fmt.Errorf("清理 WinkTun 路由失败: %w", err)
				}
			}
		}
		if result == nil {
			log.Print("WinkTun 路由清理完毕")
			m.tunRoutes = nil
		}
	}
	if m.enabledLAN != 0 {
		row := windows.MibIpInterfaceRow{Family: windows.AF_INET, InterfaceLuid: m.enabledLAN}
		err := windows.GetIpInterfaceEntry(&row)
		if err == nil && row.ForwardingEnabled != 0 {
			n, _ := net.InterfaceByIndex(int(row.InterfaceIndex))
			if m.record != nil && !m.record.SharingBefore && sharingEnabled() {
				err = errors.New("共享服务在本次加速期间启动，已保留转发设置，请核对网络共享")
			} else if m.record == nil || !m.record.matches(n, &row) {
				err = errors.New("网卡身份已变化，取消恢复")
			} else {
				err = setIPv4Forwarding(int(row.InterfaceIndex), false)
			}
		}
		if err != nil && !errors.Is(err, windows.ERROR_NOT_FOUND) {
			result = errors.Join(result, fmt.Errorf("恢复网卡转发失败: %w", err))
		} else {
			m.enabledLAN = 0
		}
	}
	if result == nil && m.record != nil {
		if err := os.Remove(m.statePath); err != nil && !errors.Is(err, os.ErrNotExist) {
			result = err
		} else {
			m.record = nil
		}
	}
	if result != nil {
		log.Print(result)
	}
	return result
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
	return RepairLogonLimit()
}

// Only migrate the exact tray action installed by this copy of WinkVPN.
const repairLogonTask = `
$ErrorActionPreference='Stop'
$t = Get-ScheduledTask -TaskPath '\' -TaskName 'WinkVPN' -ErrorAction SilentlyContinue
if (!$t -or $t.Actions.Count -ne 1 -or $t.Triggers.Count -ne 1) { return }
if ($t.Triggers[0].CimClass.CimClassName -ne 'MSFT_TaskLogonTrigger' -or
    $t.Actions[0].Execute.Trim('"') -ne $env:WINK_TRAY_EXE -or
    $t.Actions[0].Arguments -ne '--minimized' -or
    $t.Settings.ExecutionTimeLimit -notin @('PT72H','P3D')) { return }
$t.Settings.ExecutionTimeLimit='PT0S'
$result = Set-ScheduledTask -TaskPath '\' -TaskName 'WinkVPN' -Settings $t.Settings
if ($result.Settings.ExecutionTimeLimit -ne 'PT0S') { throw 'Task duration not updated' }
`

func RepairLogonLimit() error {
	if !IsAdmin() || !IsAutoStartEnabled() {
		return nil
	}
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	shell := filepath.Join(os.Getenv("SystemRoot"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
	cmd := exec.Command(shell, "-NoProfile", "-NonInteractive", "-Command", repairLogonTask)
	cmd.Env = append(os.Environ(), "WINK_TRAY_EXE="+exe)
	hideCmd(cmd)
	if err := cmd.Run(); err != nil {
		return fmt.Errorf("更新登录任务运行时限失败: %w", err)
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

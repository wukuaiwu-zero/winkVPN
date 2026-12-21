//go:build windows

package gateway

import (
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"os"
	"path/filepath"
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
)

// The write-ahead record describes only the adapter and routes owned by this run.
type journal struct {
	Version          int
	Owner            uint32
	Index            int
	LUID             uint64
	Name             string
	MAC              string
	ForwardingBefore bool
	SharingBefore    bool
	Routes           []windows.MibIpForwardRow2
}

func (j journal) valid() bool {
	if j.Version != 1 || j.Owner == 0 || j.Index <= 0 || j.LUID == 0 || j.Name == "" || j.MAC == "" || len(j.Routes) > 512 {
		return false
	}
	for _, r := range j.Routes {
		if r.InterfaceIndex == 0 || r.InterfaceLuid == 0 || r.InterfaceLuid == j.LUID ||
			r.InterfaceIndex != j.Routes[0].InterfaceIndex || r.InterfaceLuid != j.Routes[0].InterfaceLuid ||
			r.Protocol != windows.MIB_IPPROTO_NETMGMT || r.DestinationPrefix.Prefix.Family != windows.AF_INET ||
			r.DestinationPrefix.PrefixLength > 32 || r.NextHop.Family != windows.AF_INET {
			return false
		}
	}
	return true
}
func (j journal) matches(n *net.Interface, row *windows.MibIpInterfaceRow) bool {
	return n != nil && row != nil && j.Index == n.Index && uint32(j.Index) == row.InterfaceIndex && j.LUID == row.InterfaceLuid && j.Name == n.Name && j.MAC == n.HardwareAddr.String()
}

func (m *Manager) persistLocked() error {
	if m.record == nil || m.statePath == "" {
		return errors.New("未初始化网关恢复记录")
	}
	m.record.Routes = m.tunRoutes
	if !m.record.valid() {
		return errors.New("无法安全记录网卡与路由，请检查网卡后重试")
	}
	data, err := json.Marshal(m.record)
	if err != nil {
		return err
	}
	f, err := os.CreateTemp(filepath.Dir(m.statePath), "gateway-*.tmp")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	_, err = f.Write(data)
	if err == nil {
		err = f.Sync()
	}
	if err = errors.Join(err, f.Close()); err != nil {
		return err
	}
	return os.Rename(f.Name(), m.statePath)
}

func noOwnerOrCore(owner uint32) bool {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return false
	}
	defer windows.CloseHandle(snap)
	p := windows.ProcessEntry32{Size: uint32(unsafe.Sizeof(windows.ProcessEntry32{}))}
	for err = windows.Process32First(snap, &p); err == nil; err = windows.Process32Next(snap, &p) {
		if p.ProcessID == owner || strings.EqualFold(windows.UTF16ToString(p.ExeFile[:]), "sing-box.exe") {
			return false
		}
	}
	return errors.Is(err, windows.ERROR_NO_MORE_FILES)
}

// Recover runs after acquiring the console listener and before serving any requests.
func (m *Manager) Recover(dir, core string) string {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.statePath = filepath.Join(dir, "gateway-state.json")
	m.corePath = core
	data, err := os.ReadFile(m.statePath)
	if errors.Is(err, os.ErrNotExist) {
		return ""
	}
	var j journal
	if err != nil || len(data) > 256*1024 || json.Unmarshal(data, &j) != nil || !j.valid() {
		return "上次网关记录无法验证，已保留现场。请检查 gateway-state.json。"
	}
	if !noOwnerOrCore(j.Owner) {
		return "检测到可能仍在使用的网关，已跳过恢复。请关闭相关内核后重新启动。"
	}
	if !IsAdmin() {
		return "发现上次网关未正常退出，请以管理员身份重启以恢复网络。"
	}
	if !j.ForwardingBefore {
		n, _ := net.InterfaceByIndex(j.Index)
		row := windows.MibIpInterfaceRow{Family: windows.AF_INET, InterfaceLuid: j.LUID}
		if windows.GetIpInterfaceEntry(&row) != nil || !j.matches(n, &row) {
			return "上次物理网卡身份已变化，未自动修改转发。请接回原网卡后重启。"
		}
		if row.ForwardingEnabled != 0 && !j.SharingBefore && sharingEnabled() {
			return "共享服务正在运行，无法确认网卡转发归属。请核对共享设置后重启。"
		}
		m.enabledLAN = j.LUID
	}
	m.record = &j
	m.tunRoutes = j.Routes
	if err := m.cleanupLocked(); err != nil {
		return fmt.Sprintf("上次网关恢复未完成，请查看日志。%v", err)
	}
	return "上次网关未正常退出，已核对并清理本程序留下的网络设置。"
}

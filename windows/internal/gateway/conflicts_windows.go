//go:build windows

package gateway

import (
	"net"
	"path/filepath"
	"sort"
	"strings"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
	"golang.org/x/sys/windows/svc"
	"golang.org/x/sys/windows/svc/mgr"
)

func hasActiveConsole() bool {
	const uninstall = `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall`
	for _, h := range []registry.Key{registry.LOCAL_MACHINE, registry.CURRENT_USER} {
		for _, view := range []uint32{registry.WOW64_32KEY, registry.WOW64_64KEY} {
			key, err := registry.OpenKey(h, uninstall, registry.READ|view)
			if err != nil {
				continue
			}
			children, _ := key.ReadSubKeyNames(-1)
			for _, name := range children {
				item, err := registry.OpenKey(key, name, registry.QUERY_VALUE|view)
				if err != nil {
					continue
				}
				label, _, _ := item.GetStringValue("DisplayName")
				dir, _, _ := item.GetStringValue("InstallLocation")
				item.Close()
				if !strings.Contains(label, "雷神加速器") && !strings.Contains(strings.ToLower(label), "leigod") {
					continue
				}
				if filepath.IsAbs(dir) && len(filepath.VolumeName(dir)) == 2 && consoleMarker(dir, time.Now()) {
					key.Close()
					return true
				}
			}
			key.Close()
		}
	}
	return false
}

func sharingEnabled() bool {
	sc, err := windows.OpenSCManager(nil, nil, windows.SC_MANAGER_CONNECT)
	if err != nil {
		return false
	}
	defer windows.CloseServiceHandle(sc)
	// Reading service state should work without SERVICE_ALL_ACCESS.
	name, _ := windows.UTF16PtrFromString("SharedAccess")
	handle, err := windows.OpenService(sc, name, windows.SERVICE_QUERY_STATUS)
	if err != nil {
		return false
	}
	s := mgr.Service{Handle: handle}
	defer s.Close()
	state, err := s.Query()
	return err == nil && state.State == svc.Running
}

func inspectHost(info NetInfo, running bool) hostSignals {
	h := hostSignals{ics: sharingEnabled()}
	seen := map[string]bool{}
	handle, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err == nil {
		defer windows.CloseHandle(handle)
		row := windows.ProcessEntry32{Size: uint32(unsafe.Sizeof(windows.ProcessEntry32{}))}
		for e := windows.Process32First(handle, &row); e == nil; e = windows.Process32Next(handle, &row) {
			name := strings.ToLower(windows.UTF16ToString(row.ExeFile[:]))
			switch name {
			case "leishensdk.exe":
				h.sdk = true
				seen["雷神"] = true
			case "leigod.exe":
				seen["雷神"] = true
			case "clash.exe", "flclash.exe", "flclashcore.exe", "clash-verge.exe", "clash-meta.exe", "clash-win64.exe":
				seen["Clash"] = true
			case "mihomo.exe", "verge-mihomo.exe":
				seen["Mihomo"] = true
			case "v2ray.exe", "v2rayn.exe":
				seen["v2ray"] = true
			case "uu.exe", "uuaccelerator.exe":
				seen["UU"] = true
			case "zhiyou2.5.exe":
				seen["知游"] = true
			}
		}
	}
	h.activeConsole = h.sdk && hasActiveConsole()
	if h.activeConsole {
		delete(seen, "雷神")
	}
	for app := range seen {
		h.clients = append(h.clients, app)
	}
	sort.Strings(h.clients)
	if !running && info.PCIP != "" {
		h.dnsBusy = ProbeDNSBind(info.PCIP) != nil
	}
	ifaces, _ := net.Interfaces()
	best := getBestInterface()
	for _, i := range ifaces {
		if i.Name == "WinkTun" {
			h.ownTun = true
			continue
		}
		if i.Flags&net.FlagUp == 0 || i.Flags&net.FlagLoopback != 0 || i.Index == info.InterfaceIndex {
			continue
		}
		name := strings.ToLower(i.Name)
		if strings.Contains(name, "tun") || strings.Contains(name, "clash") || strings.Contains(name, "mihomo") || i.Flags&net.FlagPointToPoint != 0 || (i.Index == best && len(i.HardwareAddr) == 0) {
			if h.tunnel == "" || i.Index == best {
				h.tunnel = i.Name
			}
		}
	}
	return h
}

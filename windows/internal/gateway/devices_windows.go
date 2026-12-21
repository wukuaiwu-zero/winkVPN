//go:build windows

package gateway

import (
	"net"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

// MIB_IPNET_ROW2, netioapi.h. PhysicalAddress is IF_MAX_PHYS_ADDRESS_LENGTH bytes.
type neighborRow struct {
	Address windows.RawSockaddrInet
	Index   uint32
	LUID    uint64
	MAC     [32]byte
	Length  uint32
	State   uint32
	Flags   byte
	_       [3]byte
	Last    uint32
}
type neighborTable struct {
	Count uint32
	_     uint32
	First neighborRow
}

// Devices reads Windows' own IPv4 neighbor cache on the selected LAN.
func Devices(info NetInfo, selected, remembered string) ([]Device, error) {
	var table *neighborTable
	code, _, _ := modIphlpapi.NewProc("GetIpNetTable2").Call(windows.AF_INET, uintptr(unsafe.Pointer(&table)))
	if code != 0 {
		return nil, syscall.Errno(code)
	}
	if table == nil {
		return nil, nil
	}
	defer windows.FreeMibTable(unsafe.Pointer(table))
	var rows []Device
	for _, row := range unsafe.Slice(&table.First, table.Count) {
		if row.Index != uint32(info.InterfaceIndex) || row.Address.Family != windows.AF_INET || row.Length != 6 || row.State < 2 || row.State > 5 || row.Flags&3 != 0 {
			continue
		}
		ip := (*windows.RawSockaddrInet4)(unsafe.Pointer(&row.Address))
		rows = append(rows, Device{IP: net.IP(ip.Addr[:]).String(), MAC: net.HardwareAddr(row.MAC[:6]).String(), Recent: row.State == 5})
	}
	return knownDevices(rows, info, selected, remembered), nil
}

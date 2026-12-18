package wol

import (
	"encoding/hex"
	"errors"
	"net"
	"strings"
)

// ParseMAC parses a MAC address in colon, hyphen, or bare hex format.
func ParseMAC(raw string) (net.HardwareAddr, error) {
	cleaned := strings.TrimSpace(raw)
	if cleaned == "" {
		return nil, errors.New("MAC 地址不能为空")
	}
	if hw, err := net.ParseMAC(cleaned); err == nil && len(hw) == 6 {
		return hw, nil
	}
	hexOnly := strings.NewReplacer(":", "", "-", "", ".", "", " ", "").Replace(cleaned)
	if len(hexOnly) != 12 {
		return nil, errors.New("无效的 MAC 地址格式，示例: AA:BB:CC:DD:EE:FF")
	}
	b, err := hex.DecodeString(hexOnly)
	if err != nil || len(b) != 6 {
		return nil, errors.New("无效的 MAC 地址")
	}
	return net.HardwareAddr(b), nil
}

// BuildMagicPacket constructs a standard 102-byte Wake-on-LAN magic packet.
func BuildMagicPacket(hw net.HardwareAddr) ([]byte, error) {
	if len(hw) != 6 {
		return nil, errors.New("MAC 地址长度必须为 6 字节")
	}
	pkt := make([]byte, 102)
	for i := 0; i < 6; i++ {
		pkt[i] = 0xFF
	}
	for i := 0; i < 16; i++ {
		copy(pkt[6+i*6:6+(i+1)*6], hw)
	}
	return pkt, nil
}

// Send broadcasts a Wake-on-LAN magic packet to the given MAC address.
func Send(macStr string, broadcastIP string) error {
	hw, err := ParseMAC(macStr)
	if err != nil {
		return err
	}
	pkt, err := BuildMagicPacket(hw)
	if err != nil {
		return err
	}

	targets := collectBroadcastTargets(broadcastIP)
	var lastErr error
	sent := false
	for _, target := range targets {
		for _, port := range []int{9, 7} {
			addr := &net.UDPAddr{IP: target, Port: port}
			conn, err := net.DialUDP("udp4", nil, addr)
			if err != nil {
				lastErr = err
				continue
			}
			_, werr := conn.Write(pkt)
			_ = conn.Close()
			if werr != nil {
				lastErr = werr
				continue
			}
			sent = true
		}
	}
	if !sent && lastErr != nil {
		return lastErr
	}
	return nil
}

func collectBroadcastTargets(custom string) []net.IP {
	seen := map[string]bool{}
	var ips []net.IP
	add := func(ip net.IP) {
		if ip4 := ip.To4(); ip4 != nil {
			s := ip4.String()
			if !seen[s] {
				seen[s] = true
				ips = append(ips, ip4)
			}
		}
	}

	if custom != "" {
		if ip := net.ParseIP(strings.TrimSpace(custom)); ip != nil {
			add(ip)
		}
	}
	add(net.IPv4bcast)

	if addrs, err := net.InterfaceAddrs(); err == nil {
		for _, a := range addrs {
			ipNet, ok := a.(*net.IPNet)
			if !ok {
				continue
			}
			ip4 := ipNet.IP.To4()
			if ip4 == nil || ip4.IsLoopback() || len(ipNet.Mask) != 4 {
				continue
			}
			bcast := make(net.IP, 4)
			for i := 0; i < 4; i++ {
				bcast[i] = ip4[i] | ^ipNet.Mask[i]
			}
			add(bcast)
		}
	}
	return ips
}

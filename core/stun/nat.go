package stun

import (
	"context"
	"crypto/rand"
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"strconv"
	"time"
)

const (
	stunMagicCookie uint32 = 0x2112A442

	stunBindingRequest  uint16 = 0x0001
	stunBindingResponse uint16 = 0x0101

	attrMappedAddress    uint16 = 0x0001
	attrChangeRequest    uint16 = 0x0003
	attrXorMappedAddress uint16 = 0x0020
)

// NATResult describes Switch-equivalent NAT type and UDP connectivity via the proxy.
type NATResult struct {
	NATType      string `json:"nat_type"` // "NAT A", "NAT B", "NAT D", "NAT F"
	Label        string `json:"label"`
	SupportsUDP  bool   `json:"supports_udp"`
	ExternalAddr string `json:"external_addr,omitempty"`
	RTTMs        int64  `json:"rtt_ms"`
	Detail       string `json:"detail"`
}

var DefaultSTUNServers = []string{
	"stun.cloudflare.com:3478",
	"stun.miwifi.com:3478",
	"stun.qq.com:3478",
	"stun.l.google.com:19302",
}

// TestViaSOCKS5 runs a STUN NAT classification test through a local SOCKS5 proxy
// (typically sing-box's mixed-in on 127.0.0.1:17891).
func TestViaSOCKS5(ctx context.Context, socksAddr string, servers []string) NATResult {
	if len(servers) < 2 {
		servers = DefaultSTUNServers
	}

	assoc, err := openSOCKS5UDP(ctx, socksAddr)
	if err != nil {
		return NATResult{
			NATType:     "NAT F",
			Label:       "UDP 不可用",
			SupportsUDP: false,
			Detail:      fmt.Sprintf("SOCKS5 UDP 握手失败: %v", err),
		}
	}
	defer assoc.Close()

	type probe struct {
		addr string
		rtt  time.Duration
	}
	var results []probe
	var changeAck bool
	var lastErr error

	for _, srv := range servers {
		if ctx.Err() != nil {
			break
		}
		mapped, rtt, err := assoc.stunBind(ctx, srv, false)
		if err != nil {
			lastErr = err
			continue
		}
		results = append(results, probe{addr: mapped, rtt: rtt})

		// On the first responsive server, also try RFC3489 CHANGE-REQUEST (change IP + port)
		// to detect Full-Cone (NAT A). Many modern STUN servers ignore CHANGE-REQUEST,
		// so timeout only means NAT B rather than failure.
		if len(results) == 1 {
			if _, _, cerr := assoc.stunBind(ctx, srv, true); cerr == nil {
				changeAck = true
			}
		}

		if len(results) >= 2 {
			break
		}
	}

	if len(results) == 0 {
		detail := "节点不支持 UDP 转发或 STUN 请求超时"
		if lastErr != nil {
			detail = fmt.Sprintf("UDP 探测失败: %v", lastErr)
		}
		return NATResult{
			NATType:     "NAT F",
			Label:       "不支持 UDP",
			SupportsUDP: false,
			Detail:      detail,
		}
	}

	avgRTT := results[0].rtt.Milliseconds()
	if len(results) >= 2 {
		avgRTT = (results[0].rtt.Milliseconds() + results[1].rtt.Milliseconds()) / 2
	}

	if len(results) == 1 {
		return NATResult{
			NATType:      "NAT B",
			Label:        "UDP 可用（单服务器）",
			SupportsUDP:  true,
			ExternalAddr: results[0].addr,
			RTTMs:        avgRTT,
			Detail:       fmt.Sprintf("映射地址 %s，仅 1 台 STUN 响应", results[0].addr),
		}
	}

	if results[0].addr != results[1].addr {
		return NATResult{
			NATType:      "NAT D",
			Label:        "对称型 NAT（联机受限）",
			SupportsUDP:  true,
			ExternalAddr: fmt.Sprintf("%s / %s", results[0].addr, results[1].addr),
			RTTMs:        avgRTT,
			Detail:       "不同目标服务器映射端口不一致，部分 P2P 联机可能匹配失败",
		}
	}

	if changeAck {
		return NATResult{
			NATType:      "NAT A",
			Label:        "全锥形 NAT（联机最佳）",
			SupportsUDP:  true,
			ExternalAddr: results[0].addr,
			RTTMs:        avgRTT,
			Detail:       fmt.Sprintf("两台 STUN 映射一致 (%s) 且通过跨 IP/端口回包测试", results[0].addr),
		}
	}

	return NATResult{
		NATType:      "NAT B",
		Label:        "受限锥形 NAT（可正常联机）",
		SupportsUDP:  true,
		ExternalAddr: results[0].addr,
		RTTMs:        avgRTT,
		Detail:       fmt.Sprintf("两台 STUN 映射一致 (%s)，可正常玩马车/怪猎联机", results[0].addr),
	}
}

type socks5UDPAssoc struct {
	tcpConn net.Conn
	udpConn *net.UDPConn
	relay   *net.UDPAddr
}

func (s *socks5UDPAssoc) Close() {
	if s.udpConn != nil {
		_ = s.udpConn.Close()
	}
	if s.tcpConn != nil {
		_ = s.tcpConn.Close()
	}
}

func openSOCKS5UDP(ctx context.Context, socksAddr string) (*socks5UDPAssoc, error) {
	dialer := &net.Dialer{Timeout: 5 * time.Second}
	tcpConn, err := dialer.DialContext(ctx, "tcp", socksAddr)
	if err != nil {
		return nil, err
	}
	_ = tcpConn.SetDeadline(time.Now().Add(5 * time.Second))

	// Greeting: VER=5, NMETHODS=1, METHOD=0 (no auth)
	if _, err := tcpConn.Write([]byte{0x05, 0x01, 0x00}); err != nil {
		_ = tcpConn.Close()
		return nil, err
	}
	greetingResp := make([]byte, 2)
	if _, err := readFull(tcpConn, greetingResp); err != nil {
		_ = tcpConn.Close()
		return nil, err
	}
	if greetingResp[0] != 0x05 || greetingResp[1] != 0x00 {
		_ = tcpConn.Close()
		return nil, fmt.Errorf("socks5 auth rejected: %v", greetingResp)
	}

	// UDP ASSOCIATE: VER=5, CMD=3, RSV=0, ATYP=1, DST.ADDR=0.0.0.0, DST.PORT=0
	req := []byte{0x05, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0}
	if _, err := tcpConn.Write(req); err != nil {
		_ = tcpConn.Close()
		return nil, err
	}

	hdr := make([]byte, 4)
	if _, err := readFull(tcpConn, hdr); err != nil {
		_ = tcpConn.Close()
		return nil, err
	}
	if hdr[0] != 0x05 || hdr[1] != 0x00 {
		_ = tcpConn.Close()
		return nil, fmt.Errorf("socks5 UDP ASSOCIATE failed code=%d", hdr[1])
	}

	var relayIP net.IP
	switch hdr[3] {
	case 0x01:
		buf := make([]byte, 4)
		if _, err := readFull(tcpConn, buf); err != nil {
			_ = tcpConn.Close()
			return nil, err
		}
		relayIP = net.IP(buf)
	case 0x03:
		l := make([]byte, 1)
		if _, err := readFull(tcpConn, l); err != nil {
			_ = tcpConn.Close()
			return nil, err
		}
		buf := make([]byte, l[0])
		if _, err := readFull(tcpConn, buf); err != nil {
			_ = tcpConn.Close()
			return nil, err
		}
		ips, err := net.LookupIP(string(buf))
		if err != nil || len(ips) == 0 {
			_ = tcpConn.Close()
			return nil, fmt.Errorf("resolve relay domain failed")
		}
		relayIP = ips[0]
	case 0x04:
		buf := make([]byte, 16)
		if _, err := readFull(tcpConn, buf); err != nil {
			_ = tcpConn.Close()
			return nil, err
		}
		relayIP = net.IP(buf)
	default:
		_ = tcpConn.Close()
		return nil, fmt.Errorf("unsupported atyp %d", hdr[3])
	}

	portBuf := make([]byte, 2)
	if _, err := readFull(tcpConn, portBuf); err != nil {
		_ = tcpConn.Close()
		return nil, err
	}
	relayPort := int(binary.BigEndian.Uint16(portBuf))

	if relayIP.IsUnspecified() {
		host, _, _ := net.SplitHostPort(socksAddr)
		if parsed := net.ParseIP(host); parsed != nil {
			relayIP = parsed
		} else {
			relayIP = net.IPv4(127, 0, 0, 1)
		}
	}

	_ = tcpConn.SetDeadline(time.Time{}) // clear deadline so control socket stays alive

	udpConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4zero, Port: 0})
	if err != nil {
		_ = tcpConn.Close()
		return nil, err
	}

	return &socks5UDPAssoc{
		tcpConn: tcpConn,
		udpConn: udpConn,
		relay:   &net.UDPAddr{IP: relayIP, Port: relayPort},
	}, nil
}

func (s *socks5UDPAssoc) stunBind(ctx context.Context, server string, changeIPPort bool) (string, time.Duration, error) {
	host, portStr, err := net.SplitHostPort(server)
	if err != nil {
		return "", 0, err
	}
	port, err := strconv.Atoi(portStr)
	if err != nil {
		return "", 0, err
	}

	txID := make([]byte, 12)
	if _, err := rand.Read(txID); err != nil {
		return "", 0, err
	}
	stunReq := buildSTUNBindingRequest(txID, changeIPPort)
	pkt := wrapSOCKS5UDP(host, port, stunReq)

	timeout := 3200 * time.Millisecond
	if changeIPPort {
		timeout = 1800 * time.Millisecond
	}
	if dl, ok := ctx.Deadline(); ok {
		if rem := time.Until(dl); rem < timeout {
			timeout = rem
		}
	}
	_ = s.udpConn.SetDeadline(time.Now().Add(timeout))

	start := time.Now()
	if _, err := s.udpConn.WriteToUDP(pkt, s.relay); err != nil {
		return "", 0, err
	}

	buf := make([]byte, 2048)
	for {
		n, _, err := s.udpConn.ReadFromUDP(buf)
		if err != nil {
			return "", 0, err
		}
		payload, err := unwrapSOCKS5UDP(buf[:n])
		if err != nil {
			continue
		}
		mapped, err := parseSTUNBindingResponse(payload, txID)
		if err != nil {
			continue
		}
		return mapped, time.Since(start), nil
	}
}

func buildSTUNBindingRequest(txID []byte, changeIPPort bool) []byte {
	var attrs []byte
	if changeIPPort {
		// CHANGE-REQUEST (0x0003), len=4, flags=0x06 (change IP + change port)
		attrs = []byte{0x00, 0x03, 0x00, 0x04, 0x00, 0x00, 0x00, 0x06}
	}
	pkt := make([]byte, 20+len(attrs))
	binary.BigEndian.PutUint16(pkt[0:2], stunBindingRequest)
	binary.BigEndian.PutUint16(pkt[2:4], uint16(len(attrs)))
	binary.BigEndian.PutUint32(pkt[4:8], stunMagicCookie)
	copy(pkt[8:20], txID[:12])
	copy(pkt[20:], attrs)
	return pkt
}

func parseSTUNBindingResponse(pkt []byte, expectedTxID []byte) (string, error) {
	if len(pkt) < 20 {
		return "", errors.New("short stun packet")
	}
	msgType := binary.BigEndian.Uint16(pkt[0:2])
	if msgType != stunBindingResponse {
		return "", fmt.Errorf("unexpected stun type 0x%04x", msgType)
	}
	msgLen := int(binary.BigEndian.Uint16(pkt[2:4]))
	if 20+msgLen > len(pkt) {
		return "", errors.New("truncated stun body")
	}
	for i := 0; i < 12; i++ {
		if pkt[8+i] != expectedTxID[i] {
			return "", errors.New("txid mismatch")
		}
	}

	var fallbackMapped string
	pos := 20
	end := 20 + msgLen
	for pos+4 <= end {
		attrType := binary.BigEndian.Uint16(pkt[pos : pos+2])
		attrLen := int(binary.BigEndian.Uint16(pkt[pos+2 : pos+4]))
		pos += 4
		if pos+attrLen > end {
			break
		}
		val := pkt[pos : pos+attrLen]
		switch attrType {
		case attrXorMappedAddress:
			if addr, err := decodeMappedAddr(val, true, pkt[4:20]); err == nil {
				return addr, nil
			}
		case attrMappedAddress:
			if addr, err := decodeMappedAddr(val, false, nil); err == nil {
				fallbackMapped = addr
			}
		}
		// Attributes are padded to 4-byte boundaries.
		pad := (4 - (attrLen % 4)) % 4
		pos += attrLen + pad
	}
	if fallbackMapped != "" {
		return fallbackMapped, nil
	}
	return "", errors.New("no mapped address in stun response")
}

func decodeMappedAddr(val []byte, xor bool, cookieAndTx []byte) (string, error) {
	if len(val) < 8 {
		return "", errors.New("short mapped address")
	}
	family := val[1]
	port := binary.BigEndian.Uint16(val[2:4])
	if xor {
		port ^= uint16(stunMagicCookie >> 16)
	}
	switch family {
	case 0x01: // IPv4
		ip := make([]byte, 4)
		copy(ip, val[4:8])
		if xor {
			for i := 0; i < 4; i++ {
				ip[i] ^= cookieAndTx[i]
			}
		}
		return net.JoinHostPort(net.IP(ip).String(), strconv.Itoa(int(port))), nil
	case 0x02: // IPv6
		if len(val) < 20 {
			return "", errors.New("short ipv6 mapped address")
		}
		ip := make([]byte, 16)
		copy(ip, val[4:20])
		if xor {
			for i := 0; i < 16; i++ {
				ip[i] ^= cookieAndTx[i]
			}
		}
		return net.JoinHostPort(net.IP(ip).String(), strconv.Itoa(int(port))), nil
	default:
		return "", fmt.Errorf("unknown address family %d", family)
	}
}

func wrapSOCKS5UDP(host string, port int, payload []byte) []byte {
	ip := net.ParseIP(host)
	var header []byte
	if ip4 := ip.To4(); ip4 != nil {
		header = make([]byte, 10)
		header[3] = 0x01
		copy(header[4:8], ip4)
		binary.BigEndian.PutUint16(header[8:10], uint16(port))
	} else {
		hb := []byte(host)
		header = make([]byte, 7+len(hb))
		header[3] = 0x03
		header[4] = byte(len(hb))
		copy(header[5:5+len(hb)], hb)
		binary.BigEndian.PutUint16(header[5+len(hb):], uint16(port))
	}
	out := make([]byte, len(header)+len(payload))
	copy(out, header)
	copy(out[len(header):], payload)
	return out
}

func unwrapSOCKS5UDP(pkt []byte) ([]byte, error) {
	if len(pkt) < 10 || pkt[2] != 0x00 {
		return nil, errors.New("invalid socks5 udp packet")
	}
	atyp := pkt[3]
	offset := 4
	switch atyp {
	case 0x01:
		offset += 4 + 2
	case 0x03:
		if len(pkt) < 5 {
			return nil, errors.New("short domain header")
		}
		offset += 1 + int(pkt[4]) + 2
	case 0x04:
		offset += 16 + 2
	default:
		return nil, errors.New("unsupported atyp")
	}
	if offset > len(pkt) {
		return nil, errors.New("truncated socks5 udp header")
	}
	return pkt[offset:], nil
}

func readFull(conn net.Conn, buf []byte) (int, error) {
	total := 0
	for total < len(buf) {
		n, err := conn.Read(buf[total:])
		total += n
		if err != nil {
			return total, err
		}
	}
	return total, nil
}

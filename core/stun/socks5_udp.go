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

	bindIP := net.IPv4zero
	if relayIP.IsLoopback() {
		bindIP = net.IPv4(127, 0, 0, 1)
	}
	udpConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: bindIP, Port: 0})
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

func resolveSTUNIPv4(ctx context.Context, host string) (string, bool) {
	if ip := net.ParseIP(host); ip != nil {
		if ip4 := ip.To4(); ip4 != nil {
			return ip4.String(), true
		}
		return host, false
	}
	rctx, cancel := context.WithTimeout(ctx, 1500*time.Millisecond)
	defer cancel()
	ips, err := net.DefaultResolver.LookupIP(rctx, "ip4", host)
	if err != nil || len(ips) == 0 {
		return host, false
	}
	if ip4 := ips[0].To4(); ip4 != nil {
		return ip4.String(), true
	}
	return host, false
}

func (s *socks5UDPAssoc) stunBind(ctx context.Context, server string, changeIPPort bool) (string, string, time.Duration, error) {
	host, portStr, err := net.SplitHostPort(server)
	if err != nil {
		return "", "", 0, err
	}
	port, err := strconv.Atoi(portStr)
	if err != nil {
		return "", "", 0, err
	}

	targetHost, _ := resolveSTUNIPv4(ctx, host)
	targetKey := net.JoinHostPort(targetHost, strconv.Itoa(port))

	txID := make([]byte, 12)
	if _, err := rand.Read(txID); err != nil {
		return "", targetKey, 0, err
	}
	stunReq := buildSTUNBindingRequest(txID, changeIPPort)
	pkt := wrapSOCKS5UDP(targetHost, port, stunReq)

	timeout := 2500 * time.Millisecond
	if changeIPPort {
		timeout = 1500 * time.Millisecond
	}
	if dl, ok := ctx.Deadline(); ok {
		if rem := time.Until(dl); rem < timeout {
			timeout = rem
		}
	}
	if timeout <= 0 {
		return "", targetKey, 0, context.DeadlineExceeded
	}
	_ = s.udpConn.SetDeadline(time.Now().Add(timeout))

	start := time.Now()
	if _, err := s.udpConn.WriteToUDP(pkt, s.relay); err != nil {
		return "", targetKey, 0, err
	}

	buf := make([]byte, 2048)
	for {
		n, _, err := s.udpConn.ReadFromUDP(buf)
		if err != nil {
			return "", targetKey, 0, err
		}
		payload, err := unwrapSOCKS5UDP(buf[:n])
		if err != nil {
			continue
		}
		mapped, err := parseSTUNBindingResponse(payload, txID)
		if err != nil {
			continue
		}
		return mapped, targetKey, time.Since(start), nil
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

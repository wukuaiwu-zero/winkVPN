package stun

import (
	"context"
	"encoding/binary"
	"net"
	"testing"
	"time"
)

func TestSTUNPacketEncodeDecode(t *testing.T) {
	txID := []byte{1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12}
	req := buildSTUNBindingRequest(txID, true)
	if len(req) != 28 {
		t.Fatalf("expected 28 bytes with CHANGE-REQUEST, got %d", len(req))
	}

	// Build XOR-MAPPED-ADDRESS for 1.2.3.4:5678
	resp := make([]byte, 20+12)
	binary.BigEndian.PutUint16(resp[0:2], stunBindingResponse)
	binary.BigEndian.PutUint16(resp[2:4], 12)
	binary.BigEndian.PutUint32(resp[4:8], stunMagicCookie)
	copy(resp[8:20], txID)

	binary.BigEndian.PutUint16(resp[20:22], attrXorMappedAddress)
	binary.BigEndian.PutUint16(resp[22:24], 8)
	resp[24] = 0x00
	resp[25] = 0x01
	xPort := uint16(5678) ^ uint16(stunMagicCookie>>16)
	binary.BigEndian.PutUint16(resp[26:28], xPort)
	rawIP := []byte{1, 2, 3, 4}
	for i := 0; i < 4; i++ {
		resp[28+i] = rawIP[i] ^ resp[4+i]
	}

	mapped, err := parseSTUNBindingResponse(resp, txID)
	if err != nil {
		t.Fatalf("parseSTUNBindingResponse failed: %v", err)
	}
	if mapped != "1.2.3.4:5678" {
		t.Fatalf("expected 1.2.3.4:5678, got %s", mapped)
	}
}

func TestTestViaSOCKS5Mock(t *testing.T) {
	// Start mock UDP relay & mock STUN server.
	udpRelay, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer udpRelay.Close()
	relayPort := udpRelay.LocalAddr().(*net.UDPAddr).Port

	go func() {
		buf := make([]byte, 2048)
		for {
			n, clientAddr, err := udpRelay.ReadFromUDP(buf)
			if err != nil {
				return
			}
			payload, err := unwrapSOCKS5UDP(buf[:n])
			if err != nil || len(payload) < 20 {
				continue
			}
			// Echo back a STUN Binding Response with XOR-MAPPED-ADDRESS 203.0.113.5:40000
			resp := make([]byte, 32)
			binary.BigEndian.PutUint16(resp[0:2], stunBindingResponse)
			binary.BigEndian.PutUint16(resp[2:4], 12)
			binary.BigEndian.PutUint32(resp[4:8], stunMagicCookie)
			copy(resp[8:20], payload[8:20])
			binary.BigEndian.PutUint16(resp[20:22], attrXorMappedAddress)
			binary.BigEndian.PutUint16(resp[22:24], 8)
			resp[25] = 0x01
			binary.BigEndian.PutUint16(resp[26:28], uint16(40000)^uint16(stunMagicCookie>>16))
			ip := []byte{203, 0, 113, 5}
			for i := 0; i < 4; i++ {
				resp[28+i] = ip[i] ^ resp[4+i]
			}
			wrapped := wrapSOCKS5UDP("127.0.0.1", 3478, resp)
			_, _ = udpRelay.WriteToUDP(wrapped, clientAddr)
		}
	}()

	tcpLn, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer tcpLn.Close()

	go func() {
		for {
			conn, err := tcpLn.Accept()
			if err != nil {
				return
			}
			go func(c net.Conn) {
				defer c.Close()
				buf := make([]byte, 64)
				_, _ = c.Read(buf)
				_, _ = c.Write([]byte{0x05, 0x00})
				_, _ = c.Read(buf)
				reply := []byte{0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0}
				binary.BigEndian.PutUint16(reply[8:10], uint16(relayPort))
				_, _ = c.Write(reply)
				time.Sleep(3 * time.Second)
			}(conn)
		}
	}()

	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if ms, err := QuickRTT(ctx, tcpLn.Addr().String(), "127.0.0.1:3478"); err != nil || ms < 1 {
		t.Fatalf("quick RTT %d / %v", ms, err)
	}
	res := TestViaSOCKS5(ctx, tcpLn.Addr().String(), []string{"127.0.0.1:3478", "127.0.0.1:3479"})
	if !res.SupportsUDP || res.NATType != "NAT A" {
		t.Fatalf("expected NAT A from mock server, got %+v", res)
	}
}

func TestTestViaSOCKS5IPv4DedupAndFamilies(t *testing.T) {
	// Helper to run a mock SOCKS5 UDP relay that responds with mappedIP:port per destination port.
	startMock := func(t *testing.T, handler func(dstPort int, req []byte) (net.IP, uint16, bool)) string {
		t.Helper()
		udpRelay, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { _ = udpRelay.Close() })
		relayPort := udpRelay.LocalAddr().(*net.UDPAddr).Port

		go func() {
			buf := make([]byte, 2048)
			for {
				n, clientAddr, err := udpRelay.ReadFromUDP(buf)
				if err != nil {
					return
				}
				pkt := buf[:n]
				if len(pkt) < 10 || pkt[3] != 0x01 {
					continue
				}
				dstPort := int(binary.BigEndian.Uint16(pkt[8:10]))
				payload, err := unwrapSOCKS5UDP(pkt)
				if err != nil || len(payload) < 20 {
					continue
				}
				ip, port, ok := handler(dstPort, payload)
				if !ok {
					continue
				}
				var resp []byte
				if ip4 := ip.To4(); ip4 != nil {
					resp = make([]byte, 20+12)
					binary.BigEndian.PutUint16(resp[0:2], stunBindingResponse)
					binary.BigEndian.PutUint16(resp[2:4], 12)
					binary.BigEndian.PutUint32(resp[4:8], stunMagicCookie)
					copy(resp[8:20], payload[8:20])
					binary.BigEndian.PutUint16(resp[20:22], attrXorMappedAddress)
					binary.BigEndian.PutUint16(resp[22:24], 8)
					resp[25] = 0x01
					binary.BigEndian.PutUint16(resp[26:28], port^uint16(stunMagicCookie>>16))
					for i := 0; i < 4; i++ {
						resp[28+i] = ip4[i] ^ resp[4+i]
					}
				} else {
					ip16 := ip.To16()
					resp = make([]byte, 20+24)
					binary.BigEndian.PutUint16(resp[0:2], stunBindingResponse)
					binary.BigEndian.PutUint16(resp[2:4], 24)
					binary.BigEndian.PutUint32(resp[4:8], stunMagicCookie)
					copy(resp[8:20], payload[8:20])
					binary.BigEndian.PutUint16(resp[20:22], attrXorMappedAddress)
					binary.BigEndian.PutUint16(resp[22:24], 20)
					resp[25] = 0x02
					binary.BigEndian.PutUint16(resp[26:28], port^uint16(stunMagicCookie>>16))
					for i := 0; i < 16; i++ {
						resp[28+i] = ip16[i] ^ resp[4+i]
					}
				}
				wrapped := wrapSOCKS5UDP("127.0.0.1", dstPort, resp)
				_, _ = udpRelay.WriteToUDP(wrapped, clientAddr)
			}
		}()

		tcpLn, err := net.Listen("tcp", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { _ = tcpLn.Close() })
		go func() {
			for {
				conn, err := tcpLn.Accept()
				if err != nil {
					return
				}
				go func(c net.Conn) {
					defer c.Close()
					buf := make([]byte, 64)
					_, _ = c.Read(buf)
					_, _ = c.Write([]byte{0x05, 0x00})
					_, _ = c.Read(buf)
					reply := []byte{0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0}
					binary.BigEndian.PutUint16(reply[8:10], uint16(relayPort))
					_, _ = c.Write(reply)
					time.Sleep(3 * time.Second)
				}(conn)
			}
		}()
		return tcpLn.Addr().String()
	}

	t.Run("dedup identical target IP:port reports single-server NAT B", func(t *testing.T) {
		addr := startMock(t, func(dstPort int, req []byte) (net.IP, uint16, bool) {
			if len(req) > 20 { // ignore CHANGE-REQUEST
				return nil, 0, false
			}
			return net.IPv4(203, 0, 113, 10), 41000, true
		})
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		res := TestViaSOCKS5(ctx, addr, []string{"127.0.0.1:3478", "127.0.0.1:3478"})
		if !res.SupportsUDP || res.NATType != "NAT B" || res.Label != "UDP 可用（单服务器）" {
			t.Fatalf("expected single-server NAT B, got %+v", res)
		}
	})

	t.Run("different IPv4 mapped ports report NAT D", func(t *testing.T) {
		addr := startMock(t, func(dstPort int, req []byte) (net.IP, uint16, bool) {
			if len(req) > 20 {
				return nil, 0, false
			}
			if dstPort == 3478 {
				return net.IPv4(203, 0, 113, 10), 41000, true
			}
			return net.IPv4(203, 0, 113, 10), 42000, true
		})
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		res := TestViaSOCKS5(ctx, addr, []string{"127.0.0.1:3478", "127.0.0.1:3479"})
		if !res.SupportsUDP || res.NATType != "NAT D" {
			t.Fatalf("expected NAT D, got %+v", res)
		}
	})

	t.Run("mixed IPv4 and IPv6 mapped addresses do not falsely report NAT D", func(t *testing.T) {
		addr := startMock(t, func(dstPort int, req []byte) (net.IP, uint16, bool) {
			if len(req) > 20 {
				return nil, 0, false
			}
			if dstPort == 3478 {
				return net.ParseIP("2001:db8::1"), 41000, true
			}
			return net.IPv4(203, 0, 113, 10), 42000, true
		})
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		res := TestViaSOCKS5(ctx, addr, []string{"127.0.0.1:3478", "127.0.0.1:3479"})
		if !res.SupportsUDP || res.NATType != "NAT B" {
			t.Fatalf("expected NAT B for cross-family comparison, got %+v", res)
		}
		if res.ExternalAddr != "203.0.113.10:42000" {
			t.Fatalf("expected IPv4 external addr preferred, got %s", res.ExternalAddr)
		}
	})

	t.Run("loopback relay binds udpConn to 127.0.0.1", func(t *testing.T) {
		addr := startMock(t, func(dstPort int, req []byte) (net.IP, uint16, bool) {
			return net.IPv4(203, 0, 113, 10), 41000, true
		})
		ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
		defer cancel()
		assoc, err := openSOCKS5UDP(ctx, addr)
		if err != nil {
			t.Fatal(err)
		}
		defer assoc.Close()
		laddr := assoc.udpConn.LocalAddr().(*net.UDPAddr)
		if !laddr.IP.Equal(net.IPv4(127, 0, 0, 1)) {
			t.Fatalf("expected loopback UDP bind 127.0.0.1, got %v", laddr.IP)
		}
	})
}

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
	res := TestViaSOCKS5(ctx, tcpLn.Addr().String(), []string{"127.0.0.1:3478", "127.0.0.1:3479"})
	if !res.SupportsUDP || res.NATType != "NAT A" {
		t.Fatalf("expected NAT A from mock server, got %+v", res)
	}
}

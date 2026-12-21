package server

import (
	"context"
	"encoding/binary"
	"net"
	"net/http/httptest"
	"testing"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

func TestDNSLocalListener(t *testing.T) {
	conn, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	go func() {
		buf := make([]byte, 1024)
		n, addr, err := conn.ReadFrom(buf)
		if err != nil || n < 16 {
			return
		}
		end := 12
		for end < n && buf[end] != 0 {
			end += 1 + int(buf[end])
		}
		if end+5 > n {
			return
		}
		binary.BigEndian.PutUint16(buf[2:4], 0x8180)
		binary.BigEndian.PutUint16(buf[6:8], 1)
		binary.BigEndian.PutUint16(buf[10:12], 0)
		reply := append(buf[:end+5], 192, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 203, 0, 113, 5)
		conn.WriteTo(reply, addr)
	}()
	if check := lookupSwitch(context.Background(), conn.LocalAddr().String()); check.Level != "ok" {
		t.Fatal(check)
	}
}
func TestDesktopBoundaries(t *testing.T) {
	dir := t.TempDir()
	store, err := storage.NewStore(dir)
	if err != nil {
		t.Fatal(err)
	}
	if err = store.Update(func(s *storage.Settings) { s.TrustedIPs = []string{"192.168.1.10"} }); err != nil {
		t.Fatal(err)
	}
	h := NewController(store, runner.NewRunner("", dir), gateway.NewManager(), nil, nil).Handler()
	for _, path := range []string{"lan/devices", "diagnosis/check", "diagnosis/firewall"} {
		req := httptest.NewRequest("POST", "/api/"+path, nil)
		req.RemoteAddr = "192.168.1.10:12345"
		rec := httptest.NewRecorder()
		h.ServeHTTP(rec, req)
		if rec.Code != 403 {
			t.Fatal(path, rec.Code)
		}
	}
}

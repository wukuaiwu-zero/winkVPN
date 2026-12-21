package runner

import (
	"context"
	"encoding/binary"
	"net"
	"os"
	"path/filepath"
	"runtime"
	"testing"
	"time"
	"winkvpn/core/stun"
	"winkvpn/core/sub"
)

// Bind both test endpoints to loopback. No subscription or public STUN requests.
func TestEvaluateLocalSTUN(t *testing.T) {
	core, err := filepath.Abs("../../../.build-cache/sing-box")
	if err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS == "windows" {
		core += ".exe"
	}
	if _, err := os.Stat(core); os.IsNotExist(err) {
		t.Skip("no local sing-box")
	}
	old := stun.DefaultSTUNServers
	defer func() { stun.DefaultSTUNServers = old }()
	stun.DefaultSTUNServers = nil
	for i := 0; i < 2; i++ {
		pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		defer pc.Close()
		stun.DefaultSTUNServers = append(stun.DefaultSTUNServers, pc.LocalAddr().String())
		go func() {
			buf := make([]byte, 512)
			for {
				n, addr, err := pc.ReadFrom(buf)
				if err != nil {
					return
				}
				if n < 20 {
					continue
				}
				binary.BigEndian.PutUint16(buf[:2], 0x101)
				binary.BigEndian.PutUint16(buf[2:4], 12)
				data := append(buf[:20], 0, 1, 0, 8, 0, 1, 4, 5, 203, 0, 113, 7)
				pc.WriteTo(data, addr)
			}
		}()
	}
	dir := t.TempDir()
	r := NewRunner(core, dir)
	ctx, cancel := context.WithTimeout(t.Context(), 9*time.Second)
	defer cancel()
	node := sub.Node{Tag: "local", SupportsUDP: true, Outbound: map[string]any{"type": "direct"}}
	rating := r.Evaluate(ctx, node, true, 0, 0)
	if rating.Score == 0 || rating.Responses != 3 || rating.RTT < 1 {
		t.Fatal(rating)
	}
	files, err := os.ReadDir(dir)
	if err != nil || len(files) != 0 || r.Done() != nil {
		t.Fatal("isolated probe", files, err)
	}
}

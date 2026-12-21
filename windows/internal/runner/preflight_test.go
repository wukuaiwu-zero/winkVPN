package runner

import (
	"context"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"runtime"
	"sync/atomic"
	"testing"
	"time"

	"winkvpn/core/sub"
)

// Deliberately fail at a local HTTP proxy. This proves that the selected
// outbound is used without depending on external DNS, TLS or Internet access.
func TestPreflightLocalProxy(t *testing.T) {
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
	var hits atomic.Int32
	endpoint := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method == http.MethodConnect && r.Host == "www.gstatic.com:443" {
			hits.Add(1)
		}
		http.Error(w, "unavailable", 503)
	}))
	defer endpoint.Close()
	dir := t.TempDir()
	run := NewRunner(core, dir)
	ctx, cancel := context.WithTimeout(t.Context(), 10*time.Second)
	defer cancel()
	_, err = run.ProbeNode(ctx, sub.Node{Tag: "Test 1", Outbound: map[string]any{"type": "http", "server": "127.0.0.1", "server_port": endpoint.Listener.Addr().(*net.TCPAddr).Port}})
	if err == nil || hits.Load() == 0 {
		t.Fatalf("expected failure through local proxy: hits=%d err=%v", hits.Load(), err)
	}
	files, err := os.ReadDir(dir)
	if err != nil || len(files) > 0 || run.IsRunning() || run.Failed() || run.Done() != nil {
		t.Fatalf("probe left state behind: %v %v", files, err)
	}
}

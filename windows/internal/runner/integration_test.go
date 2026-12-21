package runner

import (
	"context"
	"encoding/json"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

// Exercise the real selector and connection accounting with loopback traffic
// only. No subscription, Windows driver or external test server is required.
func TestLocalCoreSelectorAndTraffic(t *testing.T) {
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
	bind := func() net.Listener {
		ln, err := net.Listen("tcp4", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		return ln
	}
	a, b := bind(), bind()
	api := a.Addr().(*net.TCPAddr).Port
	port := b.Addr().(*net.TCPAddr).Port
	a.Close()
	b.Close()
	cfg := fmt.Sprintf(`{"inbounds":[{"type":"mixed","tag":"mixed-in","listen":"127.0.0.1","listen_port":%d}],
 "outbounds":[{"type":"selector","tag":"proxy","outbounds":["first","second"]},{"type":"direct","tag":"first"},{"type":"direct","tag":"second"},{"type":"selector","tag":"download_proxy","outbounds":["first","second"]}],
 "experimental":{"clash_api":{"external_controller":"127.0.0.1:%d"}}}`, port, api)
	run := NewRunner(core, t.TempDir())
	if err := run.StartGateway([]byte(cfg), api, "127.0.0.1"); err != nil {
		t.Fatal(err)
	}
	defer run.Stop()
	ctx, cancel := context.WithTimeout(t.Context(), 8*time.Second)
	defer cancel()
	if err := run.SwitchNode(ctx, "second"); err != nil {
		t.Fatal(err)
	}
	if err := run.SwitchSelector(ctx, "download_proxy", "second"); err != nil {
		t.Fatal(err)
	}
	if err := run.SwitchSelector(ctx, "download_proxy", "first"); err != nil {
		t.Fatal(err)
	}
	dl, err := http.Get(fmt.Sprintf("http://127.0.0.1:%d/proxies/download_proxy", api))
	if err != nil {
		t.Fatal(err)
	}
	defer dl.Body.Close()
	var download struct{ Now string }
	if err = json.NewDecoder(dl.Body).Decode(&download); err != nil || download.Now != "first" {
		t.Fatal(download, err)
	}
	res, err := http.Get(fmt.Sprintf("http://127.0.0.1:%d/proxies/proxy", api))
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	var selector struct{ Now string }
	if err = json.NewDecoder(res.Body).Decode(&selector); err != nil || selector.Now != "second" {
		t.Fatalf("selector %v %v", selector, err)
	}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		tick := time.NewTicker(100 * time.Millisecond)
		defer tick.Stop()
		for {
			select {
			case <-ctx.Done():
				return
			case <-r.Context().Done():
				return
			case <-tick.C:
				if _, err := w.Write(make([]byte, 4096)); err != nil {
					return
				}
				w.(http.Flusher).Flush()
			}
		}
	}))
	defer server.Close()
	proxy, _ := url.Parse(fmt.Sprintf("http://127.0.0.1:%d", port))
	client := http.Client{Transport: &http.Transport{Proxy: http.ProxyURL(proxy)}, Timeout: 7 * time.Second}
	resp, err := client.Get(server.URL)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	for ctx.Err() == nil {
		if stats := run.Console(); stats != nil && stats.Peaks["second"] > 0 {
			if err := run.Stop(); err != nil || run.IsRunning() || run.Console() != nil || run.Failed() {
				t.Fatalf("stop failed: %v", err)
			}
			if !strings.Contains(strings.Join(run.Logs(), "\n"), "进程已正常退出") {
				t.Fatalf("core did not exit gracefully: %v", run.Logs())
			}
			return
		}
		time.Sleep(100 * time.Millisecond)
	}
	t.Fatalf("missing console samples: %+v", run.Console())
}

func TestUnexpectedExitAndManualRestart(t *testing.T) {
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
	r := NewRunner(core, t.TempDir())
	defer r.Stop()
	for i := 0; i < 2; i++ {
		if err := r.Start([]byte(`{"outbounds":[{"type":"direct","tag":"direct"}]}`), 0); err != nil {
			t.Fatal(err)
		}
		if r.Failed() {
			t.Fatal("stale failure after restart")
		}
		if i == 0 {
			if err := r.cmd.Process.Kill(); err != nil {
				t.Fatal(err)
			}
			select {
			case <-r.Done():
			case <-time.After(3 * time.Second):
				t.Fatal("no exit notification")
			}
			if !r.Failed() || r.IsRunning() {
				t.Fatal("unexpected exit was not distinguished from manual stop")
			}
		}
	}
}

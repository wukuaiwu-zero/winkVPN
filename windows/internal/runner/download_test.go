package runner

import (
	"bytes"
	"context"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"sync/atomic"
	"testing"
	"time"

	"winkvpn/core/config"
	"winkvpn/core/sub"
)

// Exercise the production HTTP inbound, selector and source filter on loopback.
// The upstream proxy terminates CONNECT itself and never dials the destination.
func TestDownloadProxyLocalOnly(t *testing.T) {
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
	var calls atomic.Int32
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls.Add(1)
		if r.Method != http.MethodConnect {
			t.Errorf("unexpected method %v", r.Method)
			return
		}
		conn, rw, err := w.(http.Hijacker).Hijack()
		if err != nil {
			t.Error(err)
			return
		}
		defer conn.Close()
		fmt.Fprint(rw, "HTTP/1.1 200 Connection Established\r\n\r\n")
		rw.Flush()
		conn.SetDeadline(time.Now().Add(7 * time.Second))
		req, err := http.ReadRequest(rw.Reader)
		if err != nil {
			t.Error(err)
			return
		}
		req.Body.Close()
		fmt.Fprint(rw, "HTTP/1.1 200 OK\r\nContent-Length: 409600\r\n\r\n")
		for range 100 {
			if _, err := rw.Write(make([]byte, 4096)); err != nil {
				return
			}
			if rw.Flush() != nil {
				return
			}
			time.Sleep(60 * time.Millisecond)
		}
	}))
	defer upstream.Close()
	var ports []int
	var listeners []net.Listener
	for range 2 {
		l, err := net.Listen("tcp4", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		listeners = append(listeners, l)
		ports = append(ports, l.Addr().(*net.TCPAddr).Port)
	}
	for _, l := range listeners {
		l.Close()
	}
	cfg, err := config.BuildGatewayConfig(config.GatewayOptions{
		Mode: config.ModeDownload, ConsoleIP: "192.168.1.210", LANIP: "192.168.1.20",
		ProxyPort: ports[0], ClashAPIPort: ports[1], SelectedTag: "local",
		Nodes: []sub.Node{{Tag: "local", Outbound: map[string]any{
			"type": "http", "server": "127.0.0.1", "server_port": upstream.Listener.Addr().(*net.TCPAddr).Port,
		}}},
	})
	if err != nil {
		t.Fatal(err)
	}
	cfg = bytes.ReplaceAll(cfg, []byte("192.168.1.210"), []byte("127.0.0.1"))
	cfg = bytes.ReplaceAll(cfg, []byte("192.168.1.20"), []byte("127.0.0.1"))
	run := NewRunner(core, t.TempDir())
	if err := run.StartGateway(cfg, ports[1], "127.0.0.1"); err != nil {
		t.Fatal(err)
	}
	defer run.Stop()
	proxy, _ := url.Parse(fmt.Sprintf("http://127.0.0.1:%d", ports[0]))
	request := func(ip string) (*http.Response, error) {
		dial := net.Dialer{LocalAddr: &net.TCPAddr{IP: net.ParseIP(ip)}}
		var connected atomic.Bool
		transport := &http.Transport{Proxy: http.ProxyURL(proxy), DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
			conn, err := dial.DialContext(ctx, network, addr)
			if err == nil {
				connected.Store(true)
			}
			return conn, err
		}}
		client := http.Client{Transport: transport, Timeout: 6 * time.Second}
		resp, err := client.Get("http://203.0.113.10/content")
		if !connected.Load() {
			t.Fatalf("request from %s did not reach HTTP listener: %v", ip, err)
		}
		return resp, err
	}
	denied, err := request("127.0.0.2")
	if denied != nil {
		denied.Body.Close()
	}
	if calls.Load() != 0 || (err == nil && denied.StatusCode < 400) {
		t.Fatal("unexpected proxy access by other IP")
	}
	resp, err := request("127.0.0.1")
	if err != nil {
		t.Fatalf("%v %v", err, run.Logs())
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 || calls.Load() != 1 {
		t.Fatalf("status %d, calls %d, logs %v", resp.StatusCode, calls.Load(), run.Logs())
	}
	deadline := time.Now().Add(4 * time.Second)
	for time.Now().Before(deadline) {
		if s := run.Console(); s != nil && s.Peaks["local"] > 0 && s.TCP == 1 && s.Active == 1 && s.UDP == 0 && s.LastActive > 0 {
			return
		}
		time.Sleep(100 * time.Millisecond)
	}
	t.Fatalf("missing console metrics: %+v, logs %v", run.Console(), run.Logs())
}

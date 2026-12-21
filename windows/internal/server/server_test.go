package server

import (
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"os/signal"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"winkvpn/core/config"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
)

func TestServerStatusAndLANGuard(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	run := runner.NewRunner("", tmp)
	gw := gateway.NewManager()
	ctrl := NewController(store, run, gw, nil, nil)
	h := ctrl.Handler()

	// Loopback request -> 200 JSON
	req := httptest.NewRequest(http.MethodGet, "/api/status", nil)
	req.RemoteAddr = "127.0.0.1:54321"
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200 for loopback, got %d", rec.Code)
	}
	if !strings.Contains(rec.Body.String(), `"mode":"console_only"`) {
		t.Fatalf("unexpected status JSON: %s", rec.Body.String())
	}

	// LAN IP -> 200 HTML index
	req2 := httptest.NewRequest(http.MethodGet, "/", nil)
	req2.RemoteAddr = "192.168.1.50:40000"
	rec2 := httptest.NewRecorder()
	h.ServeHTTP(rec2, req2)
	if rec2.Code != http.StatusOK || !strings.Contains(rec2.Body.String(), "WinkVPN") {
		t.Fatalf("expected index HTML for LAN IP, got code=%d", rec2.Code)
	}

	// Public IP -> 403 Forbidden
	req3 := httptest.NewRequest(http.MethodGet, "/api/status", nil)
	req3.RemoteAddr = "8.8.8.8:12345"
	rec3 := httptest.NewRecorder()
	h.ServeHTTP(rec3, req3)
	if rec3.Code != http.StatusForbidden {
		t.Fatalf("expected 403 for public IP, got %d", rec3.Code)
	}
}

func TestPreferredNodeForSwitch(t *testing.T) {
	nodes := []sub.Node{
		{Tag: "tcp", Region: "日本"},
		{Tag: "us", Region: "美国", SupportsUDP: true},
		{Tag: "hk", Region: "香港", SupportsUDP: true},
	}
	if pickPreferredNode(nodes) != "hk" || pickPreferredNode(nodes[:1]) != "tcp" {
		t.Fatal("prefer nearby UDP while preserving TCP-only subscriptions")
	}
}

func TestEmbeddedWebAssets(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	ctrl := NewController(store, runner.NewRunner("", tmp), gateway.NewManager(), nil, nil)
	h := ctrl.Handler()

	paths := []string{
		"/",
		"/qr.js",
		"/favicon.ico",
		"/icon-192.png",
		"/apple-touch-icon.png",
		"/fonts/wink-latin.woff2",
		"/fonts/wink-han.woff2",
		"/fonts/OFL-Inter.txt",
		"/fonts/OFL-Han.txt",
		"/css/themes.css",
		"/css/themes-extra.css",
		"/css/base.css",
		"/css/orbital.css",
		"/css/console.css",
		"/css/workbench.css",
		"/css/settings.css",
		"/css/overlays.css",
		"/css/responsive.css",
		"/css/dashboard.css",
		"/js/link.js",
		"/js/core.js",
		"/js/visuals.js",
		"/js/render.js",
		"/js/actions.js",
	}
	for _, p := range paths {
		req := httptest.NewRequest(http.MethodGet, p, nil)
		req.RemoteAddr = "127.0.0.1:54321"
		rec := httptest.NewRecorder()
		h.ServeHTTP(rec, req)
		if rec.Code != http.StatusOK {
			t.Errorf("GET %s: expected 200, got %d", p, rec.Code)
		}
		if rec.Body.Len() == 0 {
			t.Errorf("GET %s: expected non-empty body", p)
		}
	}
}

func TestCheckListeners(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	port := ln.Addr().(*net.TCPAddr).Port
	for _, st := range []storage.Settings{
		{ClashAPIPort: port},
		{ProxyPort: port},
		{ProxyPort: port, Mode: config.ModeDownload},
	} {
		if err := checkListeners(st, "127.0.0.1"); err == nil || !strings.Contains(err.Error(), "端口") {
			t.Fatal("missed occupied port")
		}
	}
}

func TestDownloadModePersistenceAndNATGuard(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	t.Setenv("WINK_TEST_CORE", "1")
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	run := runner.NewRunner(exe, tmp)
	ctrl := NewController(store, run, gateway.NewManager(), nil, nil)
	handler := ctrl.Handler()
	post := func(path, body string, want int) {
		t.Helper()
		req := httptest.NewRequest(http.MethodPost, "/api/"+path, strings.NewReader(body))
		req.RemoteAddr = "127.0.0.1:12345"
		rec := httptest.NewRecorder()
		handler.ServeHTTP(rec, req)
		if rec.Code != want {
			t.Fatalf("%s: %d %s", path, rec.Code, rec.Body.String())
		}
	}
	post("settings", `{"mode":"download_proxy"}`, 200)
	post("settings", `{"mode":"unknown"}`, 400)
	reload, err := storage.NewStore(tmp)
	if err != nil || reload.Get().Mode != config.ModeDownload || ctrl.Status().SwitchDNS != "" {
		t.Fatal("download settings not saved")
	}
	if err := run.Start([]byte("{}"), 0); err != nil {
		t.Fatal(err)
	}
	defer run.Stop()
	post("settings", `{"mode":"console_only"}`, 409)
	post("node/test-nat", "{}", 409)
	if err := run.Stop(); err != nil {
		t.Fatal(err)
	}
	post("settings", `{"mode":"console_only"}`, 200)
	if ctrl.Status().SwitchDNS != config.SwitchFallbackDNS {
		t.Fatal("missing gateway DNS")
	}
}

func TestExitEndpointLoopbackOnly(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	var exited atomic.Bool
	ctrl := NewController(store, runner.NewRunner("", tmp), gateway.NewManager(), nil, func() {
		exited.Store(true)
	})
	h := ctrl.Handler()

	// LAN IP must be rejected with 403
	reqLAN := httptest.NewRequest(http.MethodPost, "/api/exit", nil)
	reqLAN.RemoteAddr = "192.168.1.50:40000"
	recLAN := httptest.NewRecorder()
	h.ServeHTTP(recLAN, reqLAN)
	if recLAN.Code != http.StatusForbidden {
		t.Fatalf("expected 403 for LAN /api/exit, got %d", recLAN.Code)
	}
	time.Sleep(180 * time.Millisecond)
	if exited.Load() {
		t.Fatal("onExit must not be called for LAN request")
	}

	// Loopback IP -> 200 and calls onExit
	reqLocal := httptest.NewRequest(http.MethodPost, "/api/exit", nil)
	reqLocal.RemoteAddr = "127.0.0.1:54321"
	recLocal := httptest.NewRecorder()
	h.ServeHTTP(recLocal, reqLocal)
	if recLocal.Code != http.StatusOK {
		t.Fatalf("expected 200 for loopback /api/exit, got %d", recLocal.Code)
	}
	deadline := time.Now().Add(1 * time.Second)
	for !exited.Load() && time.Now().Before(deadline) {
		time.Sleep(20 * time.Millisecond)
	}
	if !exited.Load() {
		t.Fatal("expected onExit to be invoked for loopback /api/exit")
	}
	if err := ctrl.StartBoost(); err == nil || !strings.Contains(err.Error(), "正在退出") {
		t.Fatalf("queued start accepted during shutdown: %v", err)
	}
}

// Reuse the test executable so the fake core also works on Windows without sh.
func TestMain(m *testing.M) {
	if os.Getenv("WINK_TEST_CORE") == "1" && len(os.Args) > 1 {
		switch os.Args[1] {
		case "check":
			return
		case "run":
			stop := make(chan os.Signal, 1)
			signal.Notify(stop, os.Interrupt)
			select {
			case <-stop:
			case <-time.After(15 * time.Second):
			}
			return
		}
	}
	os.Exit(m.Run())
}

func TestTestNATImmediateTCPOnlyNode(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	if err := store.Update(func(s *storage.Settings) {
		s.SelectedTag = "http-node"
		s.Nodes = []sub.Node{
			{
				Tag:         "http-node",
				Type:        "http",
				SupportsUDP: false,
				Category:    "download",
			},
		}
	}); err != nil {
		t.Fatal(err)
	}

	t.Setenv("WINK_TEST_CORE", "1")
	fakeCore, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}

	run := runner.NewRunner(fakeCore, tmp)
	if err := run.Start([]byte(`{}`), 19090); err != nil {
		t.Fatalf("fake runner start failed: %v", err)
	}
	defer func() { _ = run.Stop() }()

	ctrl := NewController(store, run, gateway.NewManager(), nil, nil)
	h := ctrl.Handler()

	req := httptest.NewRequest(http.MethodPost, "/api/node/test-nat", nil)
	req.RemoteAddr = "127.0.0.1:54321"
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d body=%s", rec.Code, rec.Body.String())
	}

	var status StatusResponse
	if err := json.Unmarshal(rec.Body.Bytes(), &status); err != nil {
		t.Fatal(err)
	}
	if status.NAT == nil || status.NAT.NATType != "NAT F" || status.NAT.Label != "仅支持 TCP" {
		t.Fatalf("expected immediate NAT F (仅支持 TCP), got %+v", status.NAT)
	}
	if !strings.Contains(status.NAT.Detail, "HTTP") {
		t.Fatalf("expected HTTP protocol mentioned in detail, got %q", status.NAT.Detail)
	}
}

func TestRemoteApprovalAndStatusMetadata(t *testing.T) {
	tmp := t.TempDir()
	store, err := storage.NewStore(tmp)
	if err != nil {
		t.Fatal(err)
	}
	if err := store.Update(func(s *storage.Settings) {
		s.SubURL = "https://example.invalid/private"
		s.Nodes = []sub.Node{{Tag: "Tokyo", Type: "http", Server: "test.invalid", Outbound: map[string]any{"password": "secret"}}}
		s.SelectedTag = "Tokyo"
	}); err != nil {
		t.Fatal(err)
	}
	ctrl := NewController(store, runner.NewRunner("", tmp), gateway.NewManager(), nil, nil)
	h := ctrl.Handler()
	const phone = "192.168.1.4:3456"
	const pc = "127.0.0.1:7890"
	request := func(remote, path, body string, want int) string {
		t.Helper()
		method := http.MethodGet
		if body != "" {
			method = http.MethodPost
		}
		req := httptest.NewRequest(method, "/api/"+path, strings.NewReader(body))
		req.RemoteAddr = remote
		rec := httptest.NewRecorder()
		h.ServeHTTP(rec, req)
		if rec.Code != want {
			t.Fatalf("%s: HTTP %d, want %d", path, rec.Code, want)
		}
		return rec.Body.String()
	}
	request(phone, "status", "", 403)
	request(phone, "remote", `{"approve":"192.168.1.4"}`, 403)
	request(pc, "remote", `{"approve":"192.168.1.4"}`, 200)
	for _, addr := range []string{pc, phone} {
		body := request(addr, "status", "", 200)
		for _, key := range []string{"private", "sub_url", "secret", "outbound", "test.invalid"} {
			if strings.Contains(body, key) {
				t.Fatalf("unexpected %s", key)
			}
		}
		if !strings.Contains(body, "Tokyo") {
			t.Fatal("node metadata missing")
		}
	}
	request(phone, "logs", "", 403)
	request(phone, "node/preflight?tag=Tokyo", "{}", 403)
	request(pc, "node/preflight?tag=Unknown", "{}", 409)
	request(phone, "sub/update", "{}", 403)
	request(phone, "node/select", `{"tag":"Missing"}`, 400)
	if store.Get().SelectedTag != "Tokyo" || store.Get().Nodes[0].Outbound["password"] != "secret" {
		t.Fatal("stored settings changed")
	}
	request(pc, "remote", `{"revoke":"192.168.1.4"}`, 200)
	request(phone, "status", "", 403)
}

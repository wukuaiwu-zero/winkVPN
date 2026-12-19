package server

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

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
		"/css/themes.css",
		"/css/themes-extra.css",
		"/css/base.css",
		"/css/orbital.css",
		"/css/console.css",
		"/css/workbench.css",
		"/css/settings.css",
		"/css/overlays.css",
		"/css/responsive.css",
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

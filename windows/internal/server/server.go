package server

import (
	"context"
	"encoding/json"
	"fmt"
	"io/fs"
	"net"
	"net/http"
	"os"
	"runtime"
	"strings"
	"sync"
	"time"

	"winkvpn/core/config"
	"winkvpn/core/stun"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
	"winkvpn/windows/web"
)

// Controller coordinates storage, sing-box runner, and Windows gateway manager.
type Controller struct {
	mu      sync.Mutex
	store   *storage.Store
	runner  *runner.Runner
	gateway *gateway.Manager
	lastNAT *stun.NATResult
	onState func(running bool, node string)
	onExit  func()
}

// StatusResponse is returned by /api/status and state-mutating endpoints.
type StatusResponse struct {
	Running     bool               `json:"running"`
	SubURL      string             `json:"sub_url"`
	SubFormat   string             `json:"sub_format,omitempty"`
	LastUpdated string             `json:"last_updated,omitempty"`
	SelectedTag string             `json:"selected_tag"`
	Mode        string             `json:"mode"`
	HTTPPort    int                `json:"http_port"`
	ProxyPort   int                `json:"proxy_port"`
	AutoStart   bool               `json:"auto_start"`
	Nodes       []sub.Node         `json:"nodes"`
	Traffic     runner.TrafficStats `json:"traffic"`
	Net         gateway.NetInfo    `json:"net"`
	NAT         *stun.NATResult    `json:"nat,omitempty"`
}

func NewController(store *storage.Store, run *runner.Runner, gw *gateway.Manager, onState func(bool, string), onExit func()) *Controller {
	return &Controller{
		store:   store,
		runner:  run,
		gateway: gw,
		onState: onState,
		onExit:  onExit,
	}
}

func (c *Controller) Status() StatusResponse {
	st := c.store.Get()
	netInfo, _ := c.gateway.InspectLAN()
	if st.CustomSwitchIP != "" {
		netInfo.SuggestedNSIP = st.CustomSwitchIP
	}

	c.mu.Lock()
	var natCopy *stun.NATResult
	if c.lastNAT != nil {
		cp := *c.lastNAT
		natCopy = &cp
	}
	c.mu.Unlock()

	return StatusResponse{
		Running:     c.runner.IsRunning(),
		SubURL:      st.SubURL,
		SubFormat:   st.SubFormat,
		LastUpdated: st.LastUpdated,
		SelectedTag: st.SelectedTag,
		Mode:        st.Mode,
		HTTPPort:    st.HTTPPort,
		ProxyPort:   st.ProxyPort,
		AutoStart:   gateway.IsAutoStartEnabled(),
		Nodes:       st.Nodes,
		Traffic:     c.runner.Traffic(),
		Net:         netInfo,
		NAT:         natCopy,
	}
}

func (c *Controller) StartBoost() error {
	st := c.store.Get()
	if len(st.Nodes) == 0 {
		return fmt.Errorf("暂无节点，请先在「设置」中更新订阅")
	}

	netInfo, _ := c.gateway.InspectLAN()
	isWin := runtime.GOOS == "windows"

	cfgBytes, err := config.BuildGatewayConfig(config.GatewayOptions{
		Nodes:        st.Nodes,
		SelectedTag:  st.SelectedTag,
		Mode:         st.Mode,
		ProxyPort:    st.ProxyPort,
		ClashAPIPort: st.ClashAPIPort,
		EnableDNS:    isWin,
		EnableTUN:    isWin,
		LogLevel:     "info",
	})
	if err != nil {
		return err
	}

	if isWin {
		if err := c.gateway.PrepareBeforeStart(netInfo.InterfaceIndex, st.HTTPPort, st.ProxyPort); err != nil {
			return err
		}
	}

	if err := c.runner.Start(cfgBytes, st.ClashAPIPort); err != nil {
		c.gateway.Cleanup()
		return err
	}

	if isWin {
		if err := c.gateway.EnableTunForwarding(); err != nil {
			_ = c.runner.Stop()
			c.gateway.Cleanup()
			return err
		}
	}

	c.mu.Lock()
	c.lastNAT = nil
	c.mu.Unlock()

	if c.onState != nil {
		c.onState(true, st.SelectedTag)
	}
	return nil
}

func (c *Controller) StopBoost() error {
	err := c.runner.Stop()
	c.gateway.Cleanup()
	c.mu.Lock()
	c.lastNAT = nil
	c.mu.Unlock()
	if c.onState != nil {
		c.onState(false, "")
	}
	return err
}

func (c *Controller) ToggleBoost() {
	if c.runner.IsRunning() {
		_ = c.StopBoost()
	} else {
		_ = c.StartBoost()
	}
}

// Handler returns the HTTP handler with LAN-only guard and embedded UI.
func (c *Controller) Handler() http.Handler {
	mux := http.NewServeMux()

	mux.HandleFunc("/api/status", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodGet {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/sub/update", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			SubURL string `json:"sub_url"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "请求参数格式错误")
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 25*time.Second)
		defer cancel()
		res, err := sub.FetchAndParse(ctx, body.SubURL)
		if err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		if err := c.store.Update(func(s *storage.Settings) {
			s.SubURL = strings.TrimSpace(body.SubURL)
			s.SubFormat = res.Format
			s.Nodes = res.Nodes
			s.LastUpdated = storage.NowTimestamp()
			if !hasTag(res.Nodes, s.SelectedTag) {
				s.SelectedTag = pickPreferredNode(res.Nodes)
			}
		}); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/boost/start", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		if err := c.StartBoost(); err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/boost/stop", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		if err := c.StopBoost(); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/node/select", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			Tag string `json:"tag"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil || strings.TrimSpace(body.Tag) == "" {
			writeErr(w, http.StatusBadRequest, "节点名称不能为空")
			return
		}
		if err := c.store.Update(func(s *storage.Settings) {
			s.SelectedTag = body.Tag
		}); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
			return
		}
		if c.runner.IsRunning() {
			ctx, cancel := context.WithTimeout(r.Context(), 5*time.Second)
			defer cancel()
			if err := c.runner.SwitchNode(ctx, body.Tag); err != nil {
				writeErr(w, http.StatusBadRequest, err.Error())
				return
			}
			c.mu.Lock()
			c.lastNAT = nil
			c.mu.Unlock()
			if c.onState != nil {
				c.onState(true, body.Tag)
			}
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/node/test-delay", func(w http.ResponseWriter, r *http.Request) {
		tag := r.URL.Query().Get("tag")
		if tag == "" {
			writeErr(w, http.StatusBadRequest, "缺少 tag 参数")
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 7*time.Second)
		defer cancel()
		delay, err := c.runner.TestDelay(ctx, tag)
		if err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"tag": tag, "delay_ms": delay})
	})

	mux.HandleFunc("/api/node/test-nat", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		if !c.runner.IsRunning() {
			writeErr(w, http.StatusBadRequest, "请先开启加速后再测 NAT 类型")
			return
		}
		st := c.store.Get()
		ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
		defer cancel()
		nat := stun.TestViaSOCKS5(ctx, fmt.Sprintf("127.0.0.1:%d", st.ProxyPort), nil)
		c.mu.Lock()
		c.lastNAT = &nat
		c.mu.Unlock()
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/settings", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			Mode           string `json:"mode"`
			CustomSwitchIP string `json:"custom_switch_ip"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "参数格式错误")
			return
		}
		if err := c.store.Update(func(s *storage.Settings) {
			if body.Mode == config.ModeConsoleOnly || body.Mode == config.ModeGlobalRule {
				s.Mode = body.Mode
			}
			if body.CustomSwitchIP != "" {
				s.CustomSwitchIP = strings.TrimSpace(body.CustomSwitchIP)
			}
		}); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/autostart", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			Enabled bool `json:"enabled"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "参数格式错误")
			return
		}
		if err := gateway.SetAutoStart(body.Enabled); err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("/api/elevate", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		if gateway.IsAdmin() {
			writeJSON(w, http.StatusOK, map[string]any{"ok": true})
			return
		}
		if err := gateway.RelaunchAsAdmin(""); err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
		go func() {
			time.Sleep(350 * time.Millisecond)
			if c.onExit != nil {
				c.onExit()
			}
			os.Exit(0)
		}()
	})

	mux.HandleFunc("/api/power", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			Action string `json:"action"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "参数格式错误")
			return
		}
		if err := gateway.PowerControl(body.Action); err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	})

	mux.HandleFunc("/api/logs", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, http.StatusOK, map[string]any{"logs": c.runner.Logs()})
	})

	subFS, _ := fs.Sub(web.Assets, ".")
	fileServer := http.FileServer(http.FS(subFS))
	mux.Handle("/", fileServer)

	return lanOnlyMiddleware(mux)
}

func lanOnlyMiddleware(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !isLANClient(r.RemoteAddr) {
			http.Error(w, "Forbidden: LAN access only", http.StatusForbidden)
			return
		}
		next.ServeHTTP(w, r)
	})
}

func isLANClient(remoteAddr string) bool {
	host, _, err := net.SplitHostPort(remoteAddr)
	if err != nil {
		host = remoteAddr
	}
	ip := net.ParseIP(strings.TrimSpace(host))
	if ip == nil {
		return false
	}
	return ip.IsLoopback() || ip.IsPrivate() || ip.IsLinkLocalUnicast()
}

func hasTag(nodes []sub.Node, tag string) bool {
	for _, n := range nodes {
		if n.Tag == tag {
			return true
		}
	}
	return false
}

func pickPreferredNode(nodes []sub.Node) string {
	for _, n := range nodes {
		if n.Category == "gaming" && (n.Region == "日本" || n.Region == "香港") {
			return n.Tag
		}
	}
	for _, n := range nodes {
		if n.SupportsUDP {
			return n.Tag
		}
	}
	if len(nodes) > 0 {
		return nodes[0].Tag
	}
	return ""
}

func writeJSON(w http.ResponseWriter, code int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(v)
}

func writeErr(w http.ResponseWriter, code int, msg string) {
	writeJSON(w, code, map[string]string{"error": msg})
}

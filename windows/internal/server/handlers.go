package server

import (
	"context"
	"encoding/json"
	"fmt"
	"io/fs"
	"net"
	"net/http"
	"strings"
	"time"

	"winkvpn/core/config"
	"winkvpn/core/stun"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/storage"
	"winkvpn/windows/web"
)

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
		var curNode *sub.Node
		for i := range st.Nodes {
			if st.Nodes[i].Tag == st.SelectedTag {
				curNode = &st.Nodes[i]
				break
			}
		}
		if curNode != nil && !curNode.SupportsUDP {
			nat := stun.NATResult{
				NATType:     "NAT F",
				Label:       "仅支持 TCP",
				SupportsUDP: false,
				Detail:      fmt.Sprintf("当前节点「%s」为 %s 协议，不支持 UDP 转发；请切换到「联机 UDP」列表中的 TUIC / Hysteria2 / VLESS 等节点", curNode.Tag, strings.ToUpper(curNode.Type)),
			}
			c.mu.Lock()
			c.lastNAT = &nat
			c.mu.Unlock()
			writeJSON(w, http.StatusOK, c.Status())
			return
		}

		ctx, cancel := context.WithTimeout(r.Context(), 15*time.Second)
		defer cancel()
		nat := stun.TestViaSOCKS5(ctx, fmt.Sprintf("127.0.0.1:%d", st.ProxyPort), nil)
		if !nat.SupportsUDP && st.SelectedTag != "" {
			dctx, dcancel := context.WithTimeout(r.Context(), 4*time.Second)
			delay, derr := c.runner.TestDelay(dctx, st.SelectedTag)
			dcancel()
			if derr != nil {
				nat.Label = "节点无法连通"
				nat.Detail = "当前节点 TCP 与 UDP 均超时（节点可能已离线或被阻断），建议先点「批量测速」切换延迟正常的 UDP 节点"
			} else {
				nat.Label = "节点不支持 UDP"
				nat.Detail = fmt.Sprintf("当前节点 TCP 可通 (%dms)，但上游未开放 UDP 转发或 STUN 无响应，建议更换其他 UDP 节点", delay)
			}
		}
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
		if err := gateway.RelaunchAsAdmin("--wait-port"); err != nil {
			writeErr(w, http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
		go func() {
			time.Sleep(350 * time.Millisecond)
			if c.onExit != nil {
				c.onExit()
			}
		}()
	})

	mux.HandleFunc("/api/exit", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		if !isLoopbackClient(r.RemoteAddr) {
			writeErr(w, http.StatusForbidden, "仅允许本机控制台退出后台进程")
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
		go func() {
			time.Sleep(120 * time.Millisecond)
			if c.onExit != nil {
				c.onExit()
			}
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

func isLoopbackClient(remoteAddr string) bool {
	host, _, err := net.SplitHostPort(remoteAddr)
	if err != nil {
		host = remoteAddr
	}
	ip := net.ParseIP(strings.TrimSpace(host))
	return ip != nil && ip.IsLoopback()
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

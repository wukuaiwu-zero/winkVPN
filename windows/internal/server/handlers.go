package server

import (
	"context"
	"encoding/json"
	"fmt"
	"io/fs"
	"net"
	"net/http"
	"net/url"
	"slices"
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
	mux.HandleFunc("/api/remote", c.remoteAccess)
	mux.HandleFunc("POST /api/automation", c.configureAutomation)
	mux.HandleFunc("POST /api/automation/cancel", c.cancelIdle)
	mux.HandleFunc("POST /api/automation/download", c.watchDownload)
	mux.HandleFunc("POST /api/diagnosis/check", c.diagnostics)
	mux.HandleFunc("POST /api/diagnosis/firewall", c.diagnostics)
	mux.HandleFunc("GET /api/lan/devices", func(w http.ResponseWriter, r *http.Request) {
		info, err := c.gateway.InspectLAN()
		if err != nil {
			writeErr(w, 400, "请先连接电脑局域网")
			return
		}
		st := c.store.Get()
		devices, err := gateway.Devices(info, st.CustomSwitchIP, st.ConsoleMAC)
		if err != nil {
			writeErr(w, 503, "暂时无法读取设备记录，请手动填写 IP")
			return
		}
		writeJSON(w, 200, map[string]any{"devices": devices})
	})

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
		if c.runner.IsRunning() {
			writeErr(w, 409, "请先停止加速再更新订阅")
			return
		}
		if strings.TrimSpace(body.SubURL) == "" {
			body.SubURL = c.store.Get().SubURL
		}
		if body.SubURL == "" {
			writeErr(w, 400, "请填写订阅地址")
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 25*time.Second)
		defer cancel()
		res, err := sub.FetchAndParse(ctx, body.SubURL)
		if err != nil {
			writeErr(w, 400, "订阅更新失败，请检查地址、网络及订阅格式")
			return
		}
		c.ops.Lock()
		defer c.ops.Unlock()
		if c.runner.IsRunning() {
			writeErr(w, 409, "加速已开启，请停止后更新订阅")
			return
		}
		if err := c.store.Update(func(s *storage.Settings) {
			if s.SubURL != strings.TrimSpace(body.SubURL) {
				s.Sessions = nil
				s.Favorites = nil
			}
			s.SubURL = strings.TrimSpace(body.SubURL)
			s.SubFormat = res.Format
			s.Nodes = res.Nodes
			if !hasTag(res.Nodes, s.DownloadTag) {
				s.DownloadTag = ""
				s.SplitDownload = false
			}
			s.Favorites = slices.DeleteFunc(s.Favorites, func(tag string) bool { return !hasTag(res.Nodes, tag) })
			s.LastUpdated = storage.NowTimestamp()
			if !hasTag(res.Nodes, s.SelectedTag) {
				s.SelectedTag = pickPreferredNode(res.Nodes)
			}
		}); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
			return
		}
		c.mu.Lock()
		c.candidates = nil
		c.mu.Unlock()
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("POST /api/node/smart-select", c.smartSelect)
	mux.HandleFunc("POST /api/boost/quick-start", c.quickStart)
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
			Tag      string `json:"tag"`
			Download bool   `json:"download"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil || strings.TrimSpace(body.Tag) == "" {
			writeErr(w, http.StatusBadRequest, "节点名称不能为空")
			return
		}
		if err := c.selectPath(r.Context(), body.Tag, body.Download); err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, c.Status())
	})

	mux.HandleFunc("POST /api/node/preflight", c.preflight)

	mux.HandleFunc("/api/node/test-delay", func(w http.ResponseWriter, r *http.Request) {
		tag := r.URL.Query().Get("tag")
		if !hasTag(c.store.Get().Nodes, tag) {
			writeErr(w, http.StatusBadRequest, "节点不存在")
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
		if st.Mode == config.ModeDownload {
			writeErr(w, 409, "轻量下载只处理 HTTP 代理请求。检测 UDP 请切到主机网关。")
			return
		}
		session := c.runner.Done()
		saveProbe := func(nat stun.NATResult) {
			c.ops.Lock()
			defer c.ops.Unlock()
			if c.runner.Done() != session || !c.runner.IsRunning() || c.store.Get().SelectedTag != st.SelectedTag {
				writeErr(w, 409, "线路已变更，请重新检测")
				return
			}
			c.mu.Lock()
			c.lastNAT = &nat
			c.mu.Unlock()
			writeJSON(w, 200, c.Status())
		}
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
				Detail:      fmt.Sprintf("当前节点「%s」为 %s 协议，不支持 UDP 转发；请切换到「游戏联机」列表中的 TUIC / Hysteria2 / VLESS 等节点", curNode.Tag, strings.ToUpper(curNode.Type)),
			}
			saveProbe(nat)
			return
		}

		ctx, cancel := context.WithTimeout(r.Context(), 7*time.Second)
		defer cancel()
		nat := stun.TestViaSOCKS5(ctx, fmt.Sprintf("127.0.0.1:%d", st.ProxyPort), nil)
		if !nat.SupportsUDP && st.SelectedTag != "" {
			dctx, dcancel := context.WithTimeout(r.Context(), 3*time.Second)
			delay, derr := c.runner.TestDelay(dctx, st.SelectedTag)
			dcancel()
			if derr != nil {
				nat.Label = "节点无法连通"
				nat.Detail = "当前节点 TCP 与 UDP 均超时（节点可能已离线或被阻断），建议先点「批量测速」切换延迟正常的 UDP 节点"
			} else {
				nat.Label = "未收到 UDP 响应"
				nat.Detail = fmt.Sprintf("当前节点 TCP 可通 (%dms)，但上游未开放 UDP 转发或 STUN 无响应，建议更换其他 UDP 节点", delay)
			}
		}
		saveProbe(nat)
	})

	mux.HandleFunc("/api/settings", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeErr(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		var body struct {
			Mode           string    `json:"mode"`
			CustomSwitchIP *string   `json:"custom_switch_ip"`
			ConsoleMAC     string    `json:"console_mac"`
			DownloadTag    *string   `json:"download_tag"`
			SplitDownload  *bool     `json:"split_download"`
			ScenePreset    *string   `json:"scene_preset"`
			AutoFailover   *bool     `json:"auto_failover"`
			Game           *string   `json:"game"`
			Favorites      *[]string `json:"favorites"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "参数格式错误")
			return
		}
		c.ops.Lock()
		defer c.ops.Unlock()
		if c.runner.IsRunning() {
			writeErr(w, 409, "请先停止加速再修改网关设置")
			return
		}
		if body.Mode != "" && body.Mode != config.ModeConsoleOnly && body.Mode != config.ModeGlobalRule && body.Mode != config.ModeDownload {
			writeErr(w, 400, "未知分流模式")
			return
		}
		st := c.store.Get()
		if body.DownloadTag != nil && *body.DownloadTag != "" && !hasTag(st.Nodes, *body.DownloadTag) {
			writeErr(w, 400, "下载节点已失效")
			return
		}
		if body.ScenePreset != nil && !slices.Contains([]string{"balanced", "eshop_fast", "p2p_strict", "global"}, *body.ScenePreset) {
			writeErr(w, 400, "未知场景")
			return
		}
		if body.Game != nil && !slices.Contains([]string{"", "eshop", "update", "hunter", "dance", "kart", "play"}, *body.Game) {
			writeErr(w, 400, "未知游戏档案")
			return
		}
		if body.Favorites != nil {
			if len(*body.Favorites) > len(st.Nodes) {
				writeErr(w, 400, "收藏过多")
				return
			}
			for _, tag := range *body.Favorites {
				if !hasTag(st.Nodes, tag) {
					writeErr(w, 400, "请选择已有线路")
					return
				}
			}
		}
		if body.ConsoleMAC != "" && (!isLoopbackClient(r.RemoteAddr) || body.CustomSwitchIP == nil) {
			writeErr(w, 403, "请在电脑上确认主机")
			return
		}
		if body.CustomSwitchIP != nil {
			*body.CustomSwitchIP = strings.TrimSpace(*body.CustomSwitchIP)
			info, _ := c.gateway.InspectLAN()
			if body.ConsoleMAC != "" {
				devices, _ := gateway.Devices(info, "", "")
				if !slices.ContainsFunc(devices, func(d gateway.Device) bool { return d.IP == *body.CustomSwitchIP && d.MAC == body.ConsoleMAC }) {
					writeErr(w, 409, "设备记录已变化，请刷新后重新确认")
					return
				}
			}
			if *body.CustomSwitchIP != "" && !gateway.ValidSwitchIP(*body.CustomSwitchIP, info) {
				writeErr(w, 400, "请填写同一网段中可用的主机 IPv4 地址")
				return
			}
		}
		if err := c.store.Update(func(s *storage.Settings) {
			if body.DownloadTag != nil {
				s.DownloadTag = *body.DownloadTag
			}
			if body.SplitDownload != nil {
				s.SplitDownload = *body.SplitDownload
			}
			if body.ScenePreset != nil {
				s.ScenePreset = *body.ScenePreset
			}
			if body.Game != nil {
				s.Game = *body.Game
			}
			if body.AutoFailover != nil {
				s.AutoFailover = *body.AutoFailover
			}
			if body.Favorites != nil {
				s.Favorites = *body.Favorites
			}
			if body.Mode != "" {
				s.Mode = body.Mode
			}
			if body.CustomSwitchIP != nil {
				if body.ConsoleMAC != "" || s.CustomSwitchIP != *body.CustomSwitchIP {
					if s.ConsoleMAC != body.ConsoleMAC {
						s.Automation = storage.Automation{}
						c.presence = consolePresence{}
					}
					s.ConsoleMAC = body.ConsoleMAC
				}
				s.CustomSwitchIP = *body.CustomSwitchIP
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
		c.autoMu.Lock()
		c.autoChecked = time.Time{}
		c.autoMu.Unlock()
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
		// Let the local UI report a cleanup error before it closes.
		if err := c.Shutdown(); err != nil {
			writeErr(w, http.StatusInternalServerError, err.Error())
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
			Action    string `json:"action"`
			StartedAt *int64 `json:"started_at"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			writeErr(w, http.StatusBadRequest, "参数格式错误")
			return
		}
		if body.Action == "stop-and-sleep" {
			if body.StartedAt == nil {
				writeErr(w, 400, "缺少待停止的加速会话")
				return
			}
			if err := c.stopAndSleep(*body.StartedAt, gateway.PowerControl); err != nil {
				writeErr(w, 409, err.Error())
				return
			}
		} else if err := gateway.PowerControl(body.Action); err != nil {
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

	return lanOnlyMiddleware(c.authorize(mux))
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
	for _, region := range []string{"日本", "香港", "新加坡", "台湾", "韩国"} {
		for _, n := range nodes {
			if n.SupportsUDP && n.Region == region {
				return n.Tag
			}
		}
	}
	for _, n := range nodes {
		if n.SupportsUDP {
			return n.Tag
		}
	}
	for _, n := range nodes {
		if n.Region == "日本" || n.Region == "香港" {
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

// Keep Android's existing HTTP API. Approve remote IPs on the PC, never via a remote request.
func (c *Controller) remoteAccess(w http.ResponseWriter, r *http.Request) {
	c.mu.Lock()
	defer c.mu.Unlock()
	switch r.Method {
	case http.MethodPost:
		var body struct {
			Approve string `json:"approve"`
			Revoke  string `json:"revoke"`
		}
		if json.NewDecoder(r.Body).Decode(&body) != nil || (body.Revoke == "" && (body.Approve == "" || body.Approve != c.pending)) {
			writeErr(w, 400, "请求已变更，请重新确认地址")
			return
		}
		err := c.store.Update(func(s *storage.Settings) {
			if body.Revoke != "" {
				s.TrustedIPs = slices.DeleteFunc(s.TrustedIPs, func(ip string) bool { return ip == body.Revoke })
			} else if !slices.Contains(s.TrustedIPs, body.Approve) {
				s.TrustedIPs = append(s.TrustedIPs, body.Approve)
			}
		})
		if err != nil {
			writeErr(w, 500, "保存失败")
			return
		}
		if body.Revoke == "" {
			c.pending = ""
		}
	case http.MethodGet:
	default:
		writeErr(w, 405, "method not allowed")
		return
	}
	writeJSON(w, 200, map[string]any{"pending": c.pending, "trusted": c.store.Get().TrustedIPs})
}

func (c *Controller) authorize(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-store")
		w.Header().Set("X-Frame-Options", "DENY")
		if !strings.HasPrefix(r.URL.Path, "/api/") {
			next.ServeHTTP(w, r)
			return
		}
		if origin := r.Header.Get("Origin"); origin != "" {
			u, err := url.Parse(origin)
			if err != nil || u.Host != r.Host || u.Scheme != "http" {
				writeErr(w, 403, "请求来源不匹配")
				return
			}
		}
		if !isLoopbackClient(r.RemoteAddr) {
			switch r.URL.Path {
			case "/api/status", "/api/automation/cancel", "/api/automation/download", "/api/node/smart-select", "/api/boost/start", "/api/boost/quick-start", "/api/boost/stop", "/api/node/select", "/api/node/test-delay", "/api/node/test-nat", "/api/settings", "/api/power":
			default:
				writeErr(w, 403, "请在电脑端操作")
				return
			}
			host, _, _ := net.SplitHostPort(r.RemoteAddr)
			if !slices.Contains(c.store.Get().TrustedIPs, host) {
				if r.URL.Path == "/api/status" {
					c.mu.Lock()
					c.pending = host
					c.mu.Unlock()
				}
				writeErr(w, 403, "请在电脑「手机遥控」中允许此地址 "+host)
				return
			}
		}
		next.ServeHTTP(w, r)
	})
}

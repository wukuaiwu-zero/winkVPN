package server

import (
	"context"
	"errors"
	"fmt"
	"log"
	"net"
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
)

// Controller coordinates storage, sing-box runner, and Windows gateway manager.
type Controller struct {
	downloadWatch  bool            // protected by mu
	idle           idleTimer       // protected by ops
	idleSeconds    int             // protected by mu
	presence       consolePresence // protected by ops
	automationNote string          // protected by mu
	recovery       string
	ops            sync.Mutex
	probeMu        sync.Mutex
	lastRoute      routeHint // protected by probeMu
	lines          map[string]storage.Line
	monitor        gateway.ConflictMonitor
	health         *runner.Monitor
	failNote       string
	failWaiting    bool
	locked         bool
	cooldown       time.Time
	candidates     []backup
	closing        bool
	autoMu         sync.Mutex
	autoChecked    time.Time
	autoEnabled    bool
	mu             sync.Mutex
	pending        string
	activeLAN      *gateway.NetInfo
	store          *storage.Store
	runner         *runner.Runner
	gateway        *gateway.Manager
	lastNAT        *stun.NATResult
	dnsPortBusy    bool
	dnsNote        string
	onState        func(running bool, node string)
	onExit         func()
}

// StatusResponse is returned by /api/status and state-mutating endpoints.
type StatusResponse struct {
	DownloadWatch  bool               `json:"download_watch,omitempty"`
	IdleSeconds    int                `json:"idle_seconds,omitempty"`
	Automation     storage.Automation `json:"automation"`
	AutomationNote string             `json:"automation_note,omitempty"`
	Learned        map[string]string  `json:"learned"`
	QuickConfig    quickConfig        `json:"quick_config"`
	Recovery       string             `json:"recovery_note,omitempty"`
	Sessions       []storage.Session  `json:"sessions,omitempty"`
	Health         *runner.Health     `json:"health,omitempty"`
	FailNote       string             `json:"failover_note,omitempty"`
	Locked         bool               `json:"line_locked,omitempty"`
	DownloadTag    string             `json:"download_tag,omitempty"`
	SplitDownload  bool               `json:"split_download,omitempty"`
	ScenePreset    string             `json:"scene_preset,omitempty"`
	Game           string             `json:"game,omitempty"`
	AutoFailover   bool               `json:"auto_failover,omitempty"`
	Favorites      []string           `json:"favorites,omitempty"`

	Conflicts       []gateway.Conflict   `json:"conflicts,omitempty"`
	Running         bool                 `json:"running"`
	StartedAt       int64                `json:"started_at,omitempty"`
	HasSubscription bool                 `json:"has_subscription"`
	CustomSwitchIP  string               `json:"custom_switch_ip"`
	ConsoleBound    bool                 `json:"console_bound"`
	SubFormat       string               `json:"sub_format,omitempty"`
	LastUpdated     string               `json:"last_updated,omitempty"`
	SelectedTag     string               `json:"selected_tag"`
	Mode            string               `json:"mode"`
	HTTPPort        int                  `json:"http_port"`
	ProxyPort       int                  `json:"proxy_port"`
	AutoStart       bool                 `json:"auto_start"`
	Nodes           []sub.Node           `json:"nodes"`
	Console         *runner.ConsoleStats `json:"console,omitempty"`
	Traffic         runner.TrafficStats  `json:"traffic"`
	Net             gateway.NetInfo      `json:"net"`
	NAT             *stun.NATResult      `json:"nat,omitempty"`
	DNSPortBusy     bool                 `json:"dns_port_busy,omitempty"`
	DNSNote         string               `json:"dns_note,omitempty"`
	SwitchDNS       string               `json:"switch_dns"`
	CoreFailed      bool                 `json:"core_failed,omitempty"`
	Link            gateway.LinkStatus   `json:"link"`
}

// NewController initializes recovery after the app has reserved its listener.
func NewController(store *storage.Store, run *runner.Runner, gw *gateway.Manager, onState func(bool, string), onExit func()) *Controller {
	note := gw.Recover(store.DataDir(), run.CorePath())
	if note != "" {
		run.AppendLog("[WinkVPN] " + note)
		log.Print(note)
	}
	return &Controller{
		recovery: note,
		store:    store,
		runner:   run,
		gateway:  gw,
		onState:  onState,
		onExit:   onExit,
	}
}

// Do not spawn schtasks.exe on every browser's two-second status poll.
func (c *Controller) autoStart() bool {
	c.autoMu.Lock()
	defer c.autoMu.Unlock()
	if time.Since(c.autoChecked) > 30*time.Second {
		c.autoEnabled = gateway.IsAutoStartEnabled()
		c.autoChecked = time.Now()
	}
	return c.autoEnabled
}

// Status returns sanitized node metadata and a read-only session snapshot.
func (c *Controller) Status() StatusResponse {
	st := c.store.Get()
	for i, n := range st.Nodes {
		st.Nodes[i] = sub.Node{Tag: n.Tag, Type: n.Type, Region: n.Region, Category: n.Category, Tags: n.Tags, SupportsUDP: n.SupportsUDP}
	}

	running := c.runner.IsRunning()
	stats := c.runner.Console()

	c.mu.Lock()
	var natCopy *stun.NATResult
	active := c.activeLAN
	automationNote := c.automationNote
	idleSeconds := c.idleSeconds
	downloadWatch := c.downloadWatch
	var health *runner.Health
	var note string
	var locked bool
	if running && c.health != nil {
		health = c.health.Snapshot()
		note = c.failNote
		locked = c.locked || gameLock(st) || udpProtected(stats)
		if health.Tag != st.SelectedTag {
			health = nil
		}
		if health != nil && health.Bad == 0 && c.failWaiting {
			note = ""
		}
	}
	if running && c.lastNAT != nil {
		cp := *c.lastNAT
		natCopy = &cp
	}
	var dnsPortBusy bool
	var dnsNote string
	if running {
		dnsPortBusy = c.dnsPortBusy
		dnsNote = c.dnsNote
	}
	c.mu.Unlock()

	var netInfo gateway.NetInfo
	var consoleErr error
	if running && active != nil {
		netInfo = *active
	} else {
		netInfo, _ = c.gateway.InspectLAN()
		var resolved string
		resolved, _, consoleErr = resolveConsole(netInfo, st)
		if resolved != "" {
			netInfo.SuggestedNSIP = resolved
		}
	}
	link := gateway.InspectLink(netInfo, running && st.Mode != config.ModeDownload)
	issues := c.monitor.Check(netInfo, link, running, st.Mode == config.ModeDownload, false)
	if consoleErr != nil {
		issues = append(issues, gateway.Conflict{Code: "console_identity", Level: "block", Reason: consoleErr.Error()})
	}
	if dnsPortBusy {
		issues = append(issues, gateway.Conflict{Code: "dns", Level: "warn", Reason: "DNS 使用备用路径", Advice: dnsNote})
	}
	switchDNS := config.SwitchFallbackDNS
	if st.Mode == config.ModeDownload {
		switchDNS = ""
	}
	return StatusResponse{
		IdleSeconds:   idleSeconds,
		DownloadWatch: downloadWatch,
		Automation:    st.Automation, AutomationNote: automationNote,
		Learned:     learnedRoutes(st),
		QuickConfig: quickConfigFor(st),
		Recovery:    c.recovery,
		Sessions:    st.Sessions,
		// Use the same TUN-intercepted destination before and after startup.
		// Existing clients can still use the LAN listener when it is available.
		DownloadTag:     st.DownloadTag,
		SplitDownload:   st.SplitDownload,
		ScenePreset:     st.ScenePreset,
		Game:            st.Game,
		AutoFailover:    st.AutoFailover,
		Favorites:       st.Favorites,
		SwitchDNS:       switchDNS,
		Health:          health,
		FailNote:        note,
		Locked:          locked,
		Link:            link,
		Conflicts:       issues,
		CoreFailed:      c.runner.Failed(),
		Running:         running,
		StartedAt:       c.runner.StartedAtUnix(),
		HasSubscription: st.SubURL != "",
		CustomSwitchIP:  st.CustomSwitchIP,
		ConsoleBound:    st.ConsoleMAC != "",
		SubFormat:       st.SubFormat,
		LastUpdated:     st.LastUpdated,
		SelectedTag:     st.SelectedTag,
		Mode:            st.Mode,
		HTTPPort:        st.HTTPPort,
		ProxyPort:       st.ProxyPort,
		AutoStart:       c.autoStart(),
		Nodes:           st.Nodes,
		Console:         stats,
		Traffic:         c.runner.Traffic(),
		Net:             netInfo,
		NAT:             natCopy,
		DNSPortBusy:     dnsPortBusy,
		DNSNote:         dnsNote,
	}
}

// Check the two listeners before changing forwarding or starting the core.
// Keep both bound for the duration of this check to catch overlapping ports.
func checkListeners(st storage.Settings, lan string) error {
	proxyIP := "127.0.0.1"
	if st.Mode == config.ModeDownload {
		proxyIP = lan
	}
	for _, endpoint := range []struct {
		name, host string
		port       int
	}{
		{"内核控制", "127.0.0.1", st.ClashAPIPort},
		{"代理", proxyIP, st.ProxyPort},
	} {
		ln, err := net.Listen("tcp4", fmt.Sprintf("%s:%d", endpoint.host, endpoint.port))
		if err != nil {
			return fmt.Errorf("%s端口 %d 不可用，请检查端口占用及网卡地址", endpoint.name, endpoint.port)
		}
		defer ln.Close()
	}
	return nil
}

func resolveConsole(info gateway.NetInfo, st storage.Settings) (string, bool, error) {
	if st.ConsoleMAC == "" {
		return st.CustomSwitchIP, false, nil
	}
	devices, err := gateway.Devices(info, st.CustomSwitchIP, st.ConsoleMAC)
	if err != nil {
		return st.CustomSwitchIP, false, fmt.Errorf("无法核对已绑定的主机地址: %w", err)
	}
	return gateway.ResolveConsole(devices, st.CustomSwitchIP, st.ConsoleMAC)
}

// StartBoost validates network prerequisites, then starts one isolated session.
func (c *Controller) StartBoost() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	return c.startBoostLocked()
}

func (c *Controller) startBoostLocked() error {
	if c.closing {
		return errors.New("WinkVPN 正在退出")
	}
	if c.runner.IsRunning() {
		return nil
	}
	if c.activeLAN != nil {
		if err := c.cleanup(); err != nil {
			return err
		}
	}
	// A previous exit watcher may still be waiting for the operation lock.
	if err := c.gateway.Cleanup(); err != nil {
		return err
	}
	st := c.store.Get()
	if len(st.Nodes) == 0 {
		return fmt.Errorf("暂无节点，请先在「设置」中更新订阅")
	}

	netInfo, err := c.gateway.InspectLAN()
	if err != nil {
		return err
	}
	ip, _, err := resolveConsole(netInfo, st)
	if err != nil {
		return err
	}
	if ip != st.CustomSwitchIP {
		if err := c.store.Update(func(next *storage.Settings) { next.CustomSwitchIP = ip }); err != nil {
			return err
		}
		st.CustomSwitchIP = ip
		c.runner.AppendLog("[WinkVPN] 已按绑定的 MAC 更新主机地址")
	}
	if st.CustomSwitchIP != "" {
		netInfo.SuggestedNSIP = st.CustomSwitchIP
	}
	if !gateway.ValidSwitchIP(netInfo.SuggestedNSIP, netInfo) {
		return fmt.Errorf("请在设置中确认主机 IP 与电脑同网段且未被占用")
	}
	if !hasTag(st.Nodes, st.SelectedTag) {
		return fmt.Errorf("请重新选择节点")
	}
	if st.Mode != config.ModeDownload {
		for _, issue := range c.monitor.Check(netInfo, gateway.InspectLink(netInfo, false), false, false, true) {
			if issue.Level == "block" {
				return fmt.Errorf("%s。%s", issue.Reason, issue.Advice)
			}
		}
	}
	if err := checkListeners(st, netInfo.PCIP); err != nil {
		return err
	}
	useTUN := runtime.GOOS == "windows" && st.Mode != config.ModeDownload

	var dnsListen string
	enableDNS := useTUN
	var dnsPortBusy bool
	var dnsNote string

	if useTUN {
		dnsListen = strings.TrimSpace(netInfo.PCIP)
		if dnsListen == "" {
			dnsListen = "0.0.0.0"
		}
		if err := gateway.ProbeDNSBind(dnsListen); err != nil {
			enableDNS = false
			dnsPortBusy = true
			dnsNote = "电脑的 53 端口不可独占。请将 Switch 首选 DNS 设为 " + config.SwitchFallbackDNS + "，网关仍填电脑 IP。"
			c.runner.AppendLog(fmt.Sprintf("[WinkVPN] 警告: %s (详情: %v)", dnsNote, err))
		}
	}

	cfgBytes, err := config.BuildGatewayConfig(config.GatewayOptions{
		ConsoleIP:     netInfo.SuggestedNSIP,
		SplitDownload: st.SplitDownload, DownloadTag: st.DownloadTag, ScenePreset: st.ScenePreset,
		Nodes:        st.Nodes,
		SelectedTag:  st.SelectedTag,
		Mode:         st.Mode,
		ProxyPort:    st.ProxyPort,
		ClashAPIPort: st.ClashAPIPort,
		EnableDNS:    enableDNS,
		DNSListen:    dnsListen,
		EnableTUN:    useTUN,
		LANInterface: netInfo.InterfaceName,
		LANIP:        netInfo.PCIP,
		LogLevel:     "info",
	})
	if err != nil {
		return err
	}

	if useTUN {
		if err := c.gateway.PrepareBeforeStart(netInfo.InterfaceIndex, st.HTTPPort); err != nil {
			return err
		}
	}

	if err := c.runner.StartGateway(cfgBytes, st.ClashAPIPort, netInfo.SuggestedNSIP); err != nil {
		return errors.Join(err, c.gateway.Cleanup())
	}

	if useTUN {
		if err := c.gateway.EnableTunForwarding(c.runner.IsRunning); err != nil {
			detail := c.runner.LastErrorLine()
			stopErr := errors.Join(c.runner.Stop(), c.gateway.Cleanup())
			if errors.Is(err, gateway.ErrCoreExited) {
				if detail != "" {
					err = fmt.Errorf("sing-box 启动失败: %s", detail)
				} else {
					err = errors.New("sing-box 启动后异常退出，请查看运行日志")
				}
			}
			return errors.Join(err, stopErr)
		}
	}

	c.mu.Lock()
	c.lastNAT = nil
	c.activeLAN = &netInfo
	c.presence.suppress(time.Now())
	c.idle = idleTimer{}
	c.idleSeconds = 0
	c.downloadWatch = false
	c.automationNote = ""
	c.dnsPortBusy = dnsPortBusy
	c.dnsNote = dnsNote
	c.locked = false
	c.failNote = ""
	c.failWaiting = false
	c.cooldown = time.Time{}
	c.lines = make(map[string]storage.Line)
	c.beginHealth(st)
	c.mu.Unlock()

	if c.onState != nil {
		c.onState(true, st.SelectedTag)
	}
	go func(done <-chan struct{}) {
		<-done
		c.ops.Lock()
		defer c.ops.Unlock()
		if c.runner.Done() == done && c.activeLAN != nil {
			c.cleanup()
		}
	}(c.runner.Done())
	return nil
}

// StopBoost shuts down the core, restores gateway state and saves a report.
func (c *Controller) StopBoost() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	return errors.Join(c.runner.Stop(), c.cleanup())
}

// Shutdown rejects queued tray and phone starts once shutdown has begun.
func (c *Controller) Shutdown() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	c.closing = true
	return errors.Join(c.runner.Stop(), c.cleanup())
}

func (c *Controller) cleanup() error {
	err := c.gateway.Cleanup()
	c.mu.Lock()
	c.idle = idleTimer{}
	c.idleSeconds = 0
	c.downloadWatch = false
	c.automationNote = ""
	c.lastNAT = nil
	c.health.Stop()
	c.saveSession()
	c.health = nil
	c.activeLAN = nil
	c.dnsPortBusy = false
	c.dnsNote = ""
	c.mu.Unlock()
	if c.onState != nil {
		c.onState(false, "")
	}
	return err
}

// ToggleBoost handles the tray action.
func (c *Controller) ToggleBoost() {
	if c.runner.IsRunning() {
		_ = c.StopBoost()
	} else {
		_ = c.StartBoost()
	}
}

// selectNode serializes the live switch and save. Never report a change the core rejected.
func (c *Controller) selectNode(ctx context.Context, tag string) error {
	return c.selectPath(ctx, tag, false)
}

func (c *Controller) selectPath(ctx context.Context, tag string, download bool) error {
	c.ops.Lock()
	defer c.ops.Unlock()
	return c.selectLocked(ctx, tag, download, false)
}

func (c *Controller) selectLocked(ctx context.Context, tag string, download, automatic bool) error {
	st := c.store.Get()
	if !hasTag(st.Nodes, tag) {
		return errors.New("节点不存在，请刷新订阅")
	}
	selector, old := "proxy", st.SelectedTag
	if download {
		selector, old = "download_proxy", st.DownloadTag
		if !st.SplitDownload || st.ScenePreset == "global" || st.Mode == config.ModeDownload || st.DownloadTag == "" {
			return errors.New("请先停止加速并在设置中启用双线路")
		}
	}
	if old == tag {
		return nil
	}
	live := c.runner.IsRunning()
	if live {
		ctx, cancel := context.WithTimeout(ctx, 5*time.Second)
		defer cancel()
		if err := c.runner.SwitchSelector(ctx, selector, tag); err != nil {
			return err
		}
	}
	if err := c.store.Update(func(s *storage.Settings) {
		if download {
			s.DownloadTag = tag
		} else {
			s.SelectedTag = tag
		}
	}); err != nil {
		if live {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			if rollback := c.runner.SwitchSelector(ctx, selector, old); rollback != nil {
				_ = c.runner.Stop()
				c.cleanup()
				return errors.New("保存节点和回退均失败，已停止加速")
			}
		}
		return err
	}
	if download {
		return nil
	}
	c.mu.Lock()
	c.lastNAT = nil
	if live {
		c.locked = !automatic
		c.failNote = ""
		c.failWaiting = false
		c.captureLine()
		c.beginHealth(c.store.Get())
	}
	c.mu.Unlock()
	if live && c.onState != nil {
		c.onState(true, tag)
	}
	return nil
}

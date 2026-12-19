package server

import (
	"context"
	"errors"
	"fmt"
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
	ops         sync.Mutex
	closing     bool
	autoMu      sync.Mutex
	autoChecked time.Time
	autoEnabled bool
	mu          sync.Mutex
	pending     string
	activeLAN   *gateway.NetInfo
	store       *storage.Store
	runner      *runner.Runner
	gateway     *gateway.Manager
	lastNAT     *stun.NATResult
	dnsPortBusy bool
	dnsNote     string
	onState     func(running bool, node string)
	onExit      func()
}

// StatusResponse is returned by /api/status and state-mutating endpoints.
type StatusResponse struct {
	Running         bool                 `json:"running"`
	StartedAt       int64                `json:"started_at,omitempty"`
	HasSubscription bool                 `json:"has_subscription"`
	CustomSwitchIP  string               `json:"custom_switch_ip"`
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

func (c *Controller) Status() StatusResponse {
	st := c.store.Get()
	netInfo, _ := c.gateway.InspectLAN()
	if st.CustomSwitchIP != "" {
		netInfo.SuggestedNSIP = st.CustomSwitchIP
	}
	for i, n := range st.Nodes {
		st.Nodes[i] = sub.Node{Tag: n.Tag, Type: n.Type, Region: n.Region, Category: n.Category, Tags: n.Tags, SupportsUDP: n.SupportsUDP}
	}

	running := c.runner.IsRunning()

	c.mu.Lock()
	var natCopy *stun.NATResult
	if running && c.activeLAN != nil {
		netInfo = *c.activeLAN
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

	return StatusResponse{
		// Use the same TUN-intercepted destination before and after startup.
		// Existing clients can still use the LAN listener when it is available.
		SwitchDNS:       config.SwitchFallbackDNS,
		CoreFailed:      c.runner.Failed(),
		Running:         running,
		StartedAt:       c.runner.StartedAtUnix(),
		HasSubscription: st.SubURL != "",
		CustomSwitchIP:  st.CustomSwitchIP,
		SubFormat:       st.SubFormat,
		LastUpdated:     st.LastUpdated,
		SelectedTag:     st.SelectedTag,
		Mode:            st.Mode,
		HTTPPort:        st.HTTPPort,
		ProxyPort:       st.ProxyPort,
		AutoStart:       c.autoStart(),
		Nodes:           st.Nodes,
		Console:         c.runner.Console(),
		Traffic:         c.runner.Traffic(),
		Net:             netInfo,
		NAT:             natCopy,
		DNSPortBusy:     dnsPortBusy,
		DNSNote:         dnsNote,
	}
}

func (c *Controller) StartBoost() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	if c.closing {
		return errors.New("WinkVPN 正在退出")
	}
	if c.runner.IsRunning() {
		return nil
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
	if st.CustomSwitchIP != "" {
		netInfo.SuggestedNSIP = st.CustomSwitchIP
	}
	if !gateway.ValidSwitchIP(netInfo.SuggestedNSIP, netInfo) {
		return fmt.Errorf("请在设置中确认主机 IP 与电脑同网段且未被占用")
	}
	if !hasTag(st.Nodes, st.SelectedTag) {
		return fmt.Errorf("请重新选择节点")
	}
	isWin := runtime.GOOS == "windows"

	var dnsListen string
	enableDNS := isWin
	var dnsPortBusy bool
	var dnsNote string

	if isWin {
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
		ConsoleIP:    netInfo.SuggestedNSIP,
		Nodes:        st.Nodes,
		SelectedTag:  st.SelectedTag,
		Mode:         st.Mode,
		ProxyPort:    st.ProxyPort,
		ClashAPIPort: st.ClashAPIPort,
		EnableDNS:    enableDNS,
		DNSListen:    dnsListen,
		EnableTUN:    isWin,
		LANInterface: netInfo.InterfaceName,
		LANIP:        netInfo.PCIP,
		LogLevel:     "info",
	})
	if err != nil {
		return err
	}

	if isWin {
		if err := c.gateway.PrepareBeforeStart(netInfo.InterfaceIndex, st.HTTPPort); err != nil {
			return err
		}
	}

	if err := c.runner.StartGateway(cfgBytes, st.ClashAPIPort, netInfo.SuggestedNSIP); err != nil {
		return errors.Join(err, c.gateway.Cleanup())
	}

	if isWin {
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
	c.dnsPortBusy = dnsPortBusy
	c.dnsNote = dnsNote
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

func (c *Controller) StopBoost() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	return errors.Join(c.runner.Stop(), c.cleanup())
}

// Reject queued tray and phone starts once shutdown has begun.
func (c *Controller) Shutdown() error {
	c.ops.Lock()
	defer c.ops.Unlock()
	c.closing = true
	return errors.Join(c.runner.Stop(), c.cleanup())
}

func (c *Controller) cleanup() error {
	err := c.gateway.Cleanup()
	c.mu.Lock()
	c.lastNAT = nil
	c.activeLAN = nil
	c.dnsPortBusy = false
	c.dnsNote = ""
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

// selectNode serializes the live switch and save. Never report a change the core rejected.
func (c *Controller) selectNode(ctx context.Context, tag string) error {
	c.ops.Lock()
	defer c.ops.Unlock()
	st := c.store.Get()
	if !hasTag(st.Nodes, tag) {
		return errors.New("节点不存在，请刷新订阅")
	}
	if st.SelectedTag == tag {
		return nil
	}
	live := c.runner.IsRunning()
	if live {
		ctx, cancel := context.WithTimeout(ctx, 5*time.Second)
		defer cancel()
		if err := c.runner.SwitchNode(ctx, tag); err != nil {
			return err
		}
	}
	if err := c.store.Update(func(s *storage.Settings) { s.SelectedTag = tag }); err != nil {
		if live {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			if rollback := c.runner.SwitchNode(ctx, st.SelectedTag); rollback != nil {
				_ = c.runner.Stop()
				c.cleanup()
				return errors.New("保存节点和回退均失败，已停止加速")
			}
		}
		return err
	}
	c.mu.Lock()
	c.lastNAT = nil
	c.mu.Unlock()
	if live && c.onState != nil {
		c.onState(true, tag)
	}
	return nil
}

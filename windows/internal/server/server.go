package server

import (
	"fmt"
	"runtime"
	"sync"

	"winkvpn/core/config"
	"winkvpn/core/stun"
	"winkvpn/core/sub"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/storage"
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
	Running     bool                `json:"running"`
	StartedAt   int64               `json:"started_at,omitempty"`
	SubURL      string              `json:"sub_url"`
	SubFormat   string              `json:"sub_format,omitempty"`
	LastUpdated string              `json:"last_updated,omitempty"`
	SelectedTag string              `json:"selected_tag"`
	Mode        string              `json:"mode"`
	HTTPPort    int                 `json:"http_port"`
	ProxyPort   int                 `json:"proxy_port"`
	AutoStart   bool                `json:"auto_start"`
	Nodes       []sub.Node          `json:"nodes"`
	Traffic     runner.TrafficStats `json:"traffic"`
	Net         gateway.NetInfo     `json:"net"`
	NAT         *stun.NATResult     `json:"nat,omitempty"`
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
		StartedAt:   c.runner.StartedAtUnix(),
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

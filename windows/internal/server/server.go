package server

import (
	"errors"
	"fmt"
	"runtime"
	"strings"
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
	gateway     *gateway.Manager
	lastNAT     *stun.NATResult
	dnsPortBusy bool
	dnsNote     string
	onState     func(running bool, node string)
	onExit      func()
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
	DNSPortBusy bool                `json:"dns_port_busy,omitempty"`
	DNSNote     string              `json:"dns_note,omitempty"`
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

	running := c.runner.IsRunning()

	c.mu.Lock()
	var natCopy *stun.NATResult
	if c.lastNAT != nil {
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
		Running:     running,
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
		DNSPortBusy: dnsPortBusy,
		DNSNote:     dnsNote,
	}
}

func (c *Controller) StartBoost() error {
	st := c.store.Get()
	if len(st.Nodes) == 0 {
		return fmt.Errorf("暂无节点，请先在「设置」中更新订阅")
	}

	netInfo, _ := c.gateway.InspectLAN()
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
			dnsNote = fmt.Sprintf("本机 53 端口 (%s:53) 已被其他程序占用，已自动跳过本地 DNS 监听并由 WinkTun 接管公网 DNS（建议 Switch 首选 DNS 设为 223.5.5.5）", dnsListen)
			c.runner.AppendLog(fmt.Sprintf("[WinkVPN] 警告: %s (详情: %v)", dnsNote, err))
		}
	}

	cfgBytes, err := config.BuildGatewayConfig(config.GatewayOptions{
		Nodes:        st.Nodes,
		SelectedTag:  st.SelectedTag,
		Mode:         st.Mode,
		ProxyPort:    st.ProxyPort,
		ClashAPIPort: st.ClashAPIPort,
		EnableDNS:    enableDNS,
		DNSListen:    dnsListen,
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
		if err := c.gateway.EnableTunForwarding(c.runner.IsRunning); err != nil {
			detail := c.runner.LastErrorLine()
			_ = c.runner.Stop()
			c.gateway.Cleanup()
			if errors.Is(err, gateway.ErrCoreExited) {
				if detail != "" {
					return fmt.Errorf("sing-box 启动失败: %s", detail)
				}
				return fmt.Errorf("sing-box 启动后异常退出，请查看运行日志")
			}
			return err
		}
	}

	c.mu.Lock()
	c.lastNAT = nil
	c.dnsPortBusy = dnsPortBusy
	c.dnsNote = dnsNote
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

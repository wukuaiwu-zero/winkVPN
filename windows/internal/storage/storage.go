package storage

import (
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"sync"
	"time"

	"winkvpn/core/config"
	"winkvpn/core/sub"
)

// Settings holds persisted WinkVPN user settings and cached subscription nodes.
type Settings struct {
	Automation    Automation `json:"automation"`
	Sessions      []Session  `json:"sessions,omitempty"`
	DownloadTag   string     `json:"download_tag,omitempty"`
	SplitDownload bool       `json:"split_download,omitempty"`
	ScenePreset   string     `json:"scene_preset,omitempty"`
	Game          string     `json:"game,omitempty"`
	AutoFailover  bool       `json:"auto_failover,omitempty"`
	Favorites     []string   `json:"favorites,omitempty"`

	ConsoleMAC     string     `json:"console_mac,omitempty"`
	TrustedIPs     []string   `json:"trusted_ips,omitempty"`
	SubURL         string     `json:"sub_url"`
	SubFormat      string     `json:"sub_format,omitempty"`
	Nodes          []sub.Node `json:"nodes"`
	SelectedTag    string     `json:"selected_tag"`
	Mode           string     `json:"mode"` // console_only | global_rule | download_proxy
	HTTPPort       int        `json:"http_port"`
	ProxyPort      int        `json:"proxy_port"`
	ClashAPIPort   int        `json:"clash_api_port"`
	CustomSwitchIP string     `json:"custom_switch_ip,omitempty"`
	LastUpdated    string     `json:"last_updated,omitempty"`
}

type Automation struct {
	StopIdle  bool `json:"stop_idle"`
	OnConnect bool `json:"on_connect"`
}

// Store manages thread-safe JSON persistence for Settings.
type Store struct {
	mu       sync.RWMutex
	dataDir  string
	filePath string
	settings Settings
}

// DefaultDataDir returns %LOCALAPPDATA%\WinkVPN on Windows or ~/.config/winkvpn elsewhere.
func DefaultDataDir() string {
	if runtime.GOOS == "windows" {
		if base := os.Getenv("LOCALAPPDATA"); base != "" {
			return filepath.Join(base, "WinkVPN")
		}
	}
	if cfg, err := os.UserConfigDir(); err == nil && cfg != "" {
		return filepath.Join(cfg, "WinkVPN")
	}
	home, _ := os.UserHomeDir()
	return filepath.Join(home, ".winkvpn")
}

// NewStore initializes a Store in the given directory (or DefaultDataDir if empty).
func NewStore(dataDir string) (*Store, error) {
	if dataDir == "" {
		dataDir = DefaultDataDir()
	}
	if err := os.MkdirAll(dataDir, 0o755); err != nil {
		return nil, err
	}
	s := &Store{
		dataDir:  dataDir,
		filePath: filepath.Join(dataDir, "settings.json"),
		settings: defaultSettings(),
	}
	if err := s.load(); err != nil && !os.IsNotExist(err) {
		return nil, err
	}
	return s, nil
}

func defaultSettings() Settings {
	return Settings{
		Mode:         config.ModeConsoleOnly,
		HTTPPort:     17890,
		ProxyPort:    17891,
		ClashAPIPort: 19090,
	}
}

func (s *Store) DataDir() string {
	return s.dataDir
}

func (s *Store) load() error {
	raw, err := os.ReadFile(s.filePath)
	if err != nil {
		return err
	}
	var loaded Settings
	if err := json.Unmarshal(raw, &loaded); err != nil {
		return err
	}
	if loaded.Mode == "" {
		loaded.Mode = config.ModeConsoleOnly
	}
	if loaded.HTTPPort <= 0 {
		loaded.HTTPPort = 17890
	}
	if loaded.ProxyPort <= 0 {
		loaded.ProxyPort = 17891
	}
	if loaded.ClashAPIPort <= 0 {
		loaded.ClashAPIPort = 19090
	}
	s.settings = loaded
	return nil
}

// Get returns a copy of current settings.
func (s *Store) Get() Settings {
	s.mu.RLock()
	defer s.mu.RUnlock()
	cp := s.settings
	cp.Sessions = cloneHistory(cp.Sessions)
	cp.Favorites = append([]string(nil), cp.Favorites...)
	cp.TrustedIPs = append([]string(nil), cp.TrustedIPs...)
	if len(s.settings.Nodes) > 0 {
		cp.Nodes = make([]sub.Node, len(s.settings.Nodes))
		copy(cp.Nodes, s.settings.Nodes)
	}
	return cp
}

// Update mutates settings atomically and writes them to disk.
func (s *Store) Update(fn func(*Settings)) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.settings
	next.Sessions = cloneHistory(next.Sessions)
	next.Favorites = append([]string(nil), next.Favorites...)
	next.Nodes = append([]sub.Node(nil), next.Nodes...)
	next.TrustedIPs = append([]string(nil), next.TrustedIPs...)
	fn(&next)
	if next.Mode == "" {
		next.Mode = config.ModeConsoleOnly
	}
	if next.HTTPPort <= 0 {
		next.HTTPPort = 17890
	}
	if next.ProxyPort <= 0 {
		next.ProxyPort = 17891
	}
	if next.ClashAPIPort <= 0 {
		next.ClashAPIPort = 19090
	}
	data, err := json.MarshalIndent(next, "", "  ")
	if err != nil {
		return err
	}
	tmp := s.filePath + ".tmp"
	if err := os.WriteFile(tmp, data, 0o600); err != nil {
		return err
	}
	if err := os.Rename(tmp, s.filePath); err != nil {
		return err
	}
	s.settings = next
	return nil
}

// NowTimestamp returns formatted local time string.
func NowTimestamp() string {
	return time.Now().Format("2006-01-02 15:04:05")
}

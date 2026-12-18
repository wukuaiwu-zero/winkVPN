//go:build !windows

package tray

// Callbacks connects tray events to the WinkVPN application controller.
type Callbacks struct {
	DataDir       string
	OnOpenWindow  func()
	OnToggleBoost func()
	IsBoosting    func() bool
	IsAutoStart   func() bool
	OnToggleAuto  func()
	OnExit        func()
}

// Tray is a no-op handle on non-Windows dev environments.
type Tray struct{}

func Start(cb Callbacks) *Tray {
	return &Tray{}
}

func (t *Tray) UpdateTooltip(tip string) {}

func (t *Tray) Quit() {}

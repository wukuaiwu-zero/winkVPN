package tray

import _ "embed"

//go:embed winkvpn.ico
var winkvpnICO []byte

// BuildIconICO returns the embedded multi-resolution WinkVPN Windows .ico asset.
func BuildIconICO() []byte {
	out := make([]byte, len(winkvpnICO))
	copy(out, winkvpnICO)
	return out
}

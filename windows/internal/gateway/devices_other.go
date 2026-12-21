//go:build !windows

package gateway

// Devices leaves manual selection available on unsupported platforms.
func Devices(NetInfo, string, string) ([]Device, error) { return nil, nil }

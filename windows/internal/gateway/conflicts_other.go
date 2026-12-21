//go:build !windows

package gateway

func inspectHost(NetInfo, bool) hostSignals { return hostSignals{} }

package runner

import (
	"context"
	"errors"
	"net"
	"os"

	"winkvpn/core/config"
	"winkvpn/core/sub"
)

// ProbeNode reuses the same delay test as a running session without borrowing
// its files, gateway, API port or counters. The caller serializes lifecycle ops.
func (r *Runner) ProbeNode(ctx context.Context, node sub.Node) (delay int, err error) {
	if err := ctx.Err(); err != nil {
		return 0, err
	}
	dir, err := os.MkdirTemp(r.dataDir, "probe-")
	if err != nil {
		return 0, err
	}
	defer func() { err = errors.Join(err, os.RemoveAll(dir)) }()
	socket, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		return 0, err
	}
	port := socket.Addr().(*net.TCPAddr).Port
	cfg, err := config.BuildProxyConfig(config.ProxyOptions{
		Nodes: []sub.Node{node}, SelectedTag: node.Tag, ClashAPIPort: port, ProbeOnly: true, LogLevel: "warn",
	})
	socket.Close()
	if err != nil {
		return 0, err
	}
	probe := NewRunner(r.singBoxPath, dir)
	if err := probe.Start(cfg, port); err != nil {
		return 0, err
	}
	defer func() { err = errors.Join(err, probe.Stop()) }()
	return probe.TestDelay(ctx, node.Tag)
}

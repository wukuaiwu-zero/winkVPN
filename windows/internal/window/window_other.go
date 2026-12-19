//go:build !windows

package window

import (
	"fmt"
	"os/exec"
	"runtime"
)

// Open opens the WinkVPN local UI in the default browser on non-Windows dev environments.
func Open(port int, _ string) error {
	targetURL := fmt.Sprintf("http://127.0.0.1:%d", port)
	switch runtime.GOOS {
	case "darwin":
		return exec.Command("open", targetURL).Start()
	default:
		return exec.Command("xdg-open", targetURL).Start()
	}
}

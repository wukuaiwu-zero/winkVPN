//go:build !windows

package runner

import "os/exec"

func configureHiddenProc(cmd *exec.Cmd) {
	// No special flags needed on non-Windows platforms.
}

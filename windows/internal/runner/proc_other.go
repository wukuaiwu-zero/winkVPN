//go:build !windows

package runner

import (
	"os"
	"os/exec"
)

func startCore(cmd *exec.Cmd) (func(), error) {
	return func() {}, cmd.Start()
}

func interruptCore(cmd *exec.Cmd) error {
	return cmd.Process.Signal(os.Interrupt)
}

func configureHiddenProc(cmd *exec.Cmd) {
	// No special flags needed on non-Windows platforms.
}

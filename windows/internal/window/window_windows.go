//go:build windows

package window

import (
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"syscall"
)

// Open opens a clean, minimalist standalone app window (Edge/Chrome --app mode)
// without toolbars or tabs, falling back to the default browser if needed.
func Open(port int, dataDir string) error {
	targetURL := fmt.Sprintf("http://127.0.0.1:%d", port)
	args := []string{
		"--app=" + targetURL,
		"--window-size=1180,640",
		"--no-first-run",
		"--no-default-browser-check",
	}
	if dataDir != "" {
		profileDir := filepath.Join(dataDir, "ui-profile")
		if err := os.MkdirAll(profileDir, 0o755); err == nil {
			args = append(args, "--user-data-dir="+profileDir)
		}
	}

	candidates := []string{
		filepath.Join(os.Getenv("ProgramFiles(x86)"), "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(os.Getenv("ProgramFiles"), "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(os.Getenv("LOCALAPPDATA"), "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(os.Getenv("ProgramFiles"), "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(os.Getenv("ProgramFiles(x86)"), "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(os.Getenv("LOCALAPPDATA"), "Google", "Chrome", "Application", "chrome.exe"),
	}

	for _, bin := range candidates {
		if bin == "" {
			continue
		}
		if _, err := os.Stat(bin); err == nil {
			cmd := exec.Command(bin, args...)
			cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
			if err := cmd.Start(); err == nil {
				return nil
			}
		}
	}

	cmd := exec.Command("rundll32", "url.dll,FileProtocolHandler", targetURL)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	return cmd.Start()
}

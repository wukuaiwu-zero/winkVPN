//go:build !embed_core

package assets

import (
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
)

// EnsureCore locates sing-box in development mode (.build-cache, executable dir, or PATH).
func EnsureCore(dataDir string) (string, error) {
	name := "sing-box"
	if runtime.GOOS == "windows" {
		name = "sing-box.exe"
	}

	var candidates []string
	if exe, err := os.Executable(); err == nil {
		candidates = append(candidates, filepath.Join(filepath.Dir(exe), name))
	}
	if wd, err := os.Getwd(); err == nil {
		candidates = append(candidates,
			filepath.Join(wd, ".build-cache", name),
			filepath.Join(wd, "..", "..", ".build-cache", name),
		)
	}
	if dataDir != "" {
		candidates = append(candidates, filepath.Join(dataDir, "bin", name))
	}

	for _, c := range candidates {
		if info, err := os.Stat(c); err == nil && !info.IsDir() {
			abs, _ := filepath.Abs(c)
			return abs, nil
		}
	}

	if p, err := exec.LookPath(name); err == nil {
		return p, nil
	}

	return "", fmt.Errorf("未找到 %s（开发模式下请先放入 .build-cache/ 或使用 embed_core 编译单文件版本）", name)
}

//go:build embed_core

package assets

import (
	"bytes"
	"compress/gzip"
	"crypto/sha256"
	_ "embed"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path/filepath"
)

//go:embed sing-box.exe.gz
var singBoxGZ []byte

//go:embed wintun.dll.gz
var wintunGZ []byte

// EnsureCore extracts embedded sing-box.exe and wintun.dll into <dataDir>/bin/ when missing or outdated.
func EnsureCore(dataDir string) (string, error) {
	binDir := filepath.Join(dataDir, "bin")
	if err := os.MkdirAll(binDir, 0o755); err != nil {
		return "", fmt.Errorf("创建内核目录失败: %w", err)
	}

	singBoxPath := filepath.Join(binDir, "sing-box.exe")
	wintunPath := filepath.Join(binDir, "wintun.dll")

	if err := extractGzipIfNeeded(singBoxGZ, singBoxPath, 0o755); err != nil {
		return "", fmt.Errorf("释放 sing-box.exe 失败: %w", err)
	}
	if err := extractGzipIfNeeded(wintunGZ, wintunPath, 0o644); err != nil {
		return "", fmt.Errorf("释放 wintun.dll 失败: %w", err)
	}
	return singBoxPath, nil
}

func extractGzipIfNeeded(gz []byte, target string, perm os.FileMode) error {
	sum := sha256.Sum256(gz)
	expectedHash := hex.EncodeToString(sum[:])
	stampPath := target + ".sha256"

	if existing, err := os.ReadFile(stampPath); err == nil && string(existing) == expectedHash {
		if info, serr := os.Stat(target); serr == nil && info.Size() > 0 {
			return nil
		}
	}

	zr, err := gzip.NewReader(bytes.NewReader(gz))
	if err != nil {
		return err
	}
	defer zr.Close()

	tmp := target + ".tmp"
	f, err := os.OpenFile(tmp, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, perm)
	if err != nil {
		return err
	}
	if _, err := io.Copy(f, zr); err != nil {
		_ = f.Close()
		_ = os.Remove(tmp)
		return err
	}
	if err := f.Close(); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	if err := os.Rename(tmp, target); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	_ = os.WriteFile(stampPath, []byte(expectedHash), 0o644)
	return nil
}

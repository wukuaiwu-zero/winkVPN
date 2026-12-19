package runner

import (
	"fmt"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
	"time"
)

// Use a separate supervisor process so the test can kill it without calling
// Stop. No TUN, LAN, administrator privileges or subscription are required.
func TestCoreDiesWithParent(t *testing.T) {
	core, err := filepath.Abs("../../../.build-cache/sing-box.exe")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(core); os.IsNotExist(err) {
		t.Skip("no local sing-box")
	}
	if port := os.Getenv("WINK_JOB_TEST_PORT"); port != "" {
		r := NewRunner(core, os.Getenv("WINK_JOB_TEST_DIR"))
		cfg := fmt.Sprintf(`{"inbounds":[{"type":"mixed","listen":"127.0.0.1","listen_port":%s}]}`, port)
		if err := r.Start([]byte(cfg), 0); err != nil {
			t.Fatal(err)
		}
		defer r.Stop()
		if err := os.WriteFile(filepath.Join(r.dataDir, "ready"), []byte("ready"), 0600); err != nil {
			t.Fatal(err)
		}
		time.Sleep(15 * time.Second)
		return
	}
	dir := t.TempDir()
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	addr := ln.Addr().String()
	_, port, _ := net.SplitHostPort(addr)
	ln.Close()
	cmd := exec.Command(os.Args[0], "-test.run=^TestCoreDiesWithParent$")
	cmd.Env = append(os.Environ(), "WINK_JOB_TEST_DIR="+dir, "WINK_JOB_TEST_PORT="+port)
	cmd.Stderr, cmd.Stdout = os.Stderr, os.Stdout
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() {
		if cmd.ProcessState == nil {
			_ = cmd.Process.Kill()
			_ = cmd.Wait()
		}
	}()
	deadline := time.Now().Add(6 * time.Second)
	for {
		if _, err := os.Stat(filepath.Join(dir, "ready")); err == nil {
			break
		}
		if time.Now().After(deadline) {
			t.Fatal("supervisor did not start")
		}
		time.Sleep(50 * time.Millisecond)
	}
	conn, err := net.DialTimeout("tcp4", addr, time.Second)
	if err != nil {
		t.Fatal(err)
	}
	conn.Close()
	if err := cmd.Process.Kill(); err != nil {
		t.Fatal(err)
	}
	_ = cmd.Wait()
	deadline = time.Now().Add(3 * time.Second)
	for {
		ln, err := net.Listen("tcp4", addr)
		if err == nil {
			ln.Close()
			return
		}
		if time.Now().After(deadline) {
			t.Fatalf("core port still occupied after parent exit: %v", err)
		}
		time.Sleep(50 * time.Millisecond)
	}
}

package runner

import (
	"testing"
)

func TestStripANSI(t *testing.T) {
	in := "\x1b[31mFATAL\x1b[0m[0000] start service: bind error"
	want := "FATAL[0000] start service: bind error"
	if got := stripANSI(in); got != want {
		t.Fatalf("stripANSI() = %q, want %q", got, want)
	}

	infoIn := "+0800 2026-12-19 16:20:34 \x1b[36mINFO\x1b[0m inbound/tun[tun-in]: started at WinkTun"
	infoWant := "+0800 2026-12-19 16:20:34 INFO inbound/tun[tun-in]: started at WinkTun"
	if got := stripANSI(infoIn); got != infoWant {
		t.Fatalf("stripANSI() = %q, want %q", got, infoWant)
	}
}

func TestCrashSurvivesLogRotation(t *testing.T) {
	r := NewRunner("", t.TempDir())
	r.AppendLog("runtime: program exceeds 10000-thread limit")
	for i := 0; i < maxLogLines+1; i++ {
		r.AppendLog("stack trace")
	}
	if r.LastErrorLine() != "runtime: program exceeds 10000-thread limit" {
		t.Fatal("lost crash reason")
	}
}

func TestLastErrorLine(t *testing.T) {
	r := NewRunner("", t.TempDir())
	r.AppendLog("[WinkVPN] sing-box 已启动 (PID=18572)")
	r.AppendLog("+0800 2026-12-19 16:20:34 \x1b[36mINFO\x1b[0m inbound/tun[tun-in]: started at WinkTun")
	r.AppendLog("\x1b[31mFATAL\x1b[0m[0000] start service: start inbound: start inbound/direct[dns-in]: listen udp4 0.0.0.0:53: bind: Only one usage of each socket address is normally permitted.")
	r.AppendLog("[WinkVPN] sing-box 进程已退出: exit status 1")

	want := "FATAL[0000] start service: start inbound: start inbound/direct[dns-in]: listen udp4 0.0.0.0:53: bind: Only one usage of each socket address is normally permitted."
	if got := r.LastErrorLine(); got != want {
		t.Fatalf("LastErrorLine() = %q, want %q", got, want)
	}

	// Ensure older runs before the latest "已启动" line are ignored.
	r.AppendLog("[WinkVPN] sing-box 已启动 (PID=19436)")
	r.AppendLog("+0800 2026-12-19 16:20:51 \x1b[36mINFO\x1b[0m inbound/tun[tun-in]: started at WinkTun")
	r.AppendLog("[WinkVPN] sing-box 进程已退出: exit status 1")

	wantLatest := "+0800 2026-12-19 16:20:51 INFO inbound/tun[tun-in]: started at WinkTun"
	if got := r.LastErrorLine(); got != wantLatest {
		t.Fatalf("LastErrorLine() after restart = %q, want %q", got, wantLatest)
	}
}

package runner

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"time"
)

const maxLogLines = 250

var ansiEscapeRe = regexp.MustCompile("\x1b\\[[0-9;]*[a-zA-Z]")

func stripANSI(s string) string {
	return ansiEscapeRe.ReplaceAllString(s, "")
}

// TrafficStats holds live upload/download speeds in bytes per second.
type TrafficStats struct {
	UpBps   int64 `json:"up_bps"`
	DownBps int64 `json:"down_bps"`
}

// Runner manages the sing-box core child process and its Clash API.
type Runner struct {
	mu           sync.Mutex
	singBoxPath  string
	dataDir      string
	clashAPIPort int
	cmd          *exec.Cmd
	running      bool
	stopping     bool
	failed       bool
	crashHeader  string
	startedAt    time.Time
	done         chan struct{}
	cancelWatch  context.CancelFunc
	traffic      TrafficStats
	console      *ConsoleStats
	lastConsole  *ConsoleStats
	logs         []string
	httpClient   *http.Client
}

// NewRunner creates a Runner instance.
func NewRunner(singBoxPath, dataDir string) *Runner {
	return &Runner{
		singBoxPath: singBoxPath,
		dataDir:     dataDir,
		httpClient:  &http.Client{Timeout: 6 * time.Second},
	}
}

// Start writes the config file and launches sing-box.exe silently.
func (r *Runner) Start(cfgJSON []byte, clashAPIPort int) error {
	return r.StartGateway(cfgJSON, clashAPIPort, "")
}

// StartGateway also tracks proxied connections for the supplied console IP.
func (r *Runner) StartGateway(cfgJSON []byte, clashAPIPort int, ip string) error {
	r.mu.Lock()
	if r.running {
		r.mu.Unlock()
		if err := r.Stop(); err != nil {
			return err
		}
		r.mu.Lock()
	}

	if r.singBoxPath == "" {
		r.mu.Unlock()
		return fmt.Errorf("未配置 sing-box 内核路径")
	}
	if err := os.MkdirAll(r.dataDir, 0o755); err != nil {
		r.mu.Unlock()
		return err
	}
	cfgPath := filepath.Join(r.dataDir, "runtime-config.json")
	if err := os.WriteFile(cfgPath, cfgJSON, 0o600); err != nil {
		r.mu.Unlock()
		return err
	}

	// Verify config before spawning so errors are clear.
	checkCmd := exec.Command(r.singBoxPath, "check", "-c", cfgPath)
	checkCmd.Dir = filepath.Dir(r.singBoxPath)
	configureHiddenProc(checkCmd)
	if out, err := checkCmd.CombinedOutput(); err != nil {
		r.mu.Unlock()
		return fmt.Errorf("配置校验失败: %w (%s)", err, strings.TrimSpace(string(out)))
	}

	cmd := exec.Command(r.singBoxPath, "run", "-c", cfgPath)
	// Crucial on Windows so sing-box.exe loads wintun.dll from the same directory.
	cmd.Dir = filepath.Dir(r.singBoxPath)

	stdout, err := cmd.StdoutPipe()
	if err != nil {
		r.mu.Unlock()
		return err
	}
	stderr, err := cmd.StderrPipe()
	if err != nil {
		r.mu.Unlock()
		return err
	}

	release, err := startCore(cmd)
	if err != nil {
		r.mu.Unlock()
		return fmt.Errorf("启动 sing-box 失败: %w", err)
	}

	watchCtx, cancelWatch := context.WithCancel(context.Background())
	done := make(chan struct{})
	r.cmd = cmd
	r.running = true
	r.stopping, r.failed, r.crashHeader = false, false, ""
	r.startedAt = time.Now()
	r.clashAPIPort = clashAPIPort
	r.done = done
	r.cancelWatch = cancelWatch
	r.traffic = TrafficStats{}
	r.console = nil
	r.lastConsole = nil
	r.appendLogLocked(fmt.Sprintf("[WinkVPN] sing-box 已启动 (PID=%d)", cmd.Process.Pid))
	r.mu.Unlock()

	var logWG sync.WaitGroup
	logWG.Add(2)
	go r.consumeLogs(stdout, &logWG)
	go r.consumeLogs(stderr, &logWG)
	go r.watchTraffic(watchCtx, clashAPIPort)
	if ip != "" {
		go r.watchConsole(watchCtx, clashAPIPort, ip)
	}
	go r.waitProcess(cmd, &logWG, done, release)

	// Wait briefly to confirm it didn't crash immediately on bind/TUN creation.
	time.Sleep(450 * time.Millisecond)
	if !r.IsRunning() {
		select {
		case <-done:
		case <-time.After(500 * time.Millisecond):
		}
		if detail := r.LastErrorLine(); detail != "" {
			return fmt.Errorf("sing-box 启动失败: %s", detail)
		}
		return fmt.Errorf("sing-box 启动后立即退出，请检查日志或确认是否拥有管理员权限")
	}
	return nil
}

// Stop terminates the sing-box process cleanly.
func (r *Runner) Stop() error {
	r.mu.Lock()
	if !r.running || r.cmd == nil {
		r.running = false
		r.startedAt = time.Time{}
		r.mu.Unlock()
		return nil
	}
	cmd := r.cmd
	done := r.done
	r.stopping = true
	if r.cancelWatch != nil {
		r.cancelWatch()
	}
	r.appendLogLocked("[WinkVPN] 正在停止 sing-box...")
	r.mu.Unlock()

	if err := interruptCore(cmd); err == nil {
		select {
		case <-done:
			return nil
		case <-time.After(4 * time.Second):
		}
		log.Printf("sing-box 未及时退出，将强制停止")
	} else {
		log.Printf("通知 sing-box 退出失败: %v", err)
	}
	_ = cmd.Process.Kill()
	select {
	case <-done:
		return nil
	case <-time.After(2 * time.Second):
		return fmt.Errorf("等待 sing-box 退出超时")
	}
}

// Done closes when this particular process exits, including an unexpected exit.
func (r *Runner) Done() <-chan struct{} {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.done
}

// IsRunning reports whether sing-box is currently running.
func (r *Runner) IsRunning() bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.running
}

// Failed distinguishes an unexpected exit from a user-initiated stop.
func (r *Runner) Failed() bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.failed
}

// StartedAtUnix returns the current boost session start time in Unix milliseconds, or 0 if idle.
func (r *Runner) StartedAtUnix() int64 {
	r.mu.Lock()
	defer r.mu.Unlock()
	if !r.running || r.startedAt.IsZero() {
		return 0
	}
	return r.startedAt.UnixMilli()
}

// Traffic returns the latest measured upload/download speeds in bytes/sec.
func (r *Runner) Traffic() TrafficStats {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.traffic
}

// Logs returns a copy of recent log lines.
func (r *Runner) Logs() []string {
	r.mu.Lock()
	defer r.mu.Unlock()
	out := make([]string, len(r.logs))
	copy(out, r.logs)
	return out
}

// LastErrorLine returns the most relevant error line from the latest sing-box run.
func (r *Runner) LastErrorLine() string {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.crashHeader != "" {
		return r.crashHeader
	}
	startIdx := 0
	for i := len(r.logs) - 1; i >= 0; i-- {
		if strings.Contains(r.logs[i], "[WinkVPN] sing-box 已启动") {
			startIdx = i + 1
			break
		}
	}

	var fallbackCore string
	var fallbackAny string
	for i := len(r.logs) - 1; i >= startIdx; i-- {
		line := strings.TrimSpace(stripANSI(r.logs[i]))
		if line == "" {
			continue
		}
		if fallbackAny == "" {
			fallbackAny = line
		}
		if strings.HasPrefix(line, "[WinkVPN]") {
			continue
		}
		if fallbackCore == "" {
			fallbackCore = line
		}
		upper := strings.ToUpper(line)
		if strings.Contains(upper, "FATAL") || strings.Contains(upper, "ERROR") {
			return line
		}
	}
	if fallbackCore != "" {
		return fallbackCore
	}
	return fallbackAny
}

// SwitchNode switches the active proxy node via Clash API without restarting TUN.
func (r *Runner) SwitchNode(ctx context.Context, tag string) error {
	return r.SwitchSelector(ctx, "proxy", tag)
}

// SwitchSelector changes the main or download path for new connections.
func (r *Runner) SwitchSelector(ctx context.Context, selector, tag string) error {
	if selector != "proxy" && selector != "download_proxy" {
		return fmt.Errorf("未知线路组")
	}
	r.mu.Lock()
	running := r.running
	port := r.clashAPIPort
	r.mu.Unlock()
	if !running || port <= 0 {
		return fmt.Errorf("加速尚未启动")
	}

	payload, _ := json.Marshal(map[string]string{"name": tag})
	endpoint := fmt.Sprintf("http://127.0.0.1:%d/proxies/%s", port, selector)
	req, err := http.NewRequestWithContext(ctx, http.MethodPut, endpoint, bytes.NewReader(payload))
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", "application/json")
	resp, err := r.httpClient.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode >= 300 {
		b, _ := io.ReadAll(io.LimitReader(resp.Body, 512))
		return fmt.Errorf("切换节点失败 HTTP %d: %s", resp.StatusCode, strings.TrimSpace(string(b)))
	}
	r.appendLog(fmt.Sprintf("[WinkVPN] %s 已切换节点: %s", selector, tag))
	return nil
}

// TestDelay measures HTTP latency to gstatic generate_204 through the given node tag via Clash API.
func (r *Runner) TestDelay(ctx context.Context, tag string) (int, error) {
	r.mu.Lock()
	running := r.running
	port := r.clashAPIPort
	r.mu.Unlock()
	if !running || port <= 0 {
		return 0, fmt.Errorf("请先启动加速后再测速")
	}

	escaped := url.PathEscape(tag)
	endpoint := fmt.Sprintf("http://127.0.0.1:%d/proxies/%s/delay?timeout=5000&url=%s",
		port, escaped, url.QueryEscape("https://www.gstatic.com/generate_204"))
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return 0, err
	}
	resp, err := r.httpClient.Do(req)
	if err != nil {
		return 0, err
	}
	defer resp.Body.Close()
	if resp.StatusCode >= 300 {
		return 0, fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	var res struct {
		Delay int `json:"delay"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&res); err != nil {
		return 0, err
	}
	return res.Delay, nil
}

func (r *Runner) consumeLogs(rc io.ReadCloser, wg *sync.WaitGroup) {
	defer wg.Done()
	defer rc.Close()
	scanner := bufio.NewScanner(rc)
	buf := make([]byte, 0, 16*1024)
	scanner.Buffer(buf, 256*1024)
	for scanner.Scan() {
		r.appendLog(stripANSI(scanner.Text()))
	}
}

func (r *Runner) waitProcess(cmd *exec.Cmd, logWG *sync.WaitGroup, done chan struct{}, release func()) {
	defer close(done)
	logWG.Wait()
	err := cmd.Wait()
	release()
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.cmd == cmd {
		r.running = false
		r.failed = !r.stopping
		if r.failed {
			log.Printf("sing-box 意外退出，退出码 %d", cmd.ProcessState.ExitCode())
			if r.crashHeader != "" {
				r.appendLogLocked("[WinkVPN] 内核异常摘要 " + r.crashHeader)
			}
		}
		r.startedAt = time.Time{}
		r.traffic = TrafficStats{}
		r.console = nil
		if r.cancelWatch != nil {
			r.cancelWatch()
		}
		if err != nil {
			r.appendLogLocked(fmt.Sprintf("[WinkVPN] sing-box 进程已退出: %v", err))
		} else {
			r.appendLogLocked("[WinkVPN] sing-box 进程已正常退出")
		}
	}
}

func (r *Runner) watchTraffic(ctx context.Context, port int) {
	endpoint := fmt.Sprintf("http://127.0.0.1:%d/traffic", port)
	client := &http.Client{}
	for ctx.Err() == nil {
		req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
		if err != nil {
			return
		}
		resp, err := client.Do(req)
		if err != nil {
			select {
			case <-ctx.Done():
				return
			case <-time.After(800 * time.Millisecond):
				continue
			}
		}
		dec := json.NewDecoder(resp.Body)
		for ctx.Err() == nil {
			var pkt struct {
				Up   int64 `json:"up"`
				Down int64 `json:"down"`
			}
			if err := dec.Decode(&pkt); err != nil {
				break
			}
			r.mu.Lock()
			if ctx.Err() == nil {
				r.traffic = TrafficStats{UpBps: pkt.Up, DownBps: pkt.Down}
			}
			r.mu.Unlock()
		}
		_ = resp.Body.Close()
		select {
		case <-ctx.Done():
			return
		case <-time.After(800 * time.Millisecond):
		}
	}
}

// AppendLog adds a diagnostic line to the runner log buffer.
func (r *Runner) AppendLog(line string) {
	r.appendLog(line)
}

func (r *Runner) appendLog(line string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.appendLogLocked(line)
}

func (r *Runner) appendLogLocked(line string) {
	// A Go runtime dump can displace its cause from the bounded log in milliseconds.
	if r.crashHeader == "" && (strings.HasPrefix(line, "panic:") ||
		strings.HasPrefix(line, "fatal error:") || strings.HasPrefix(line, "runtime: program exceeds")) {
		r.crashHeader = line
	}
	if len(r.logs) >= maxLogLines {
		copy(r.logs, r.logs[1:])
		r.logs[len(r.logs)-1] = line
		return
	}
	r.logs = append(r.logs, line)
}

// CorePath returns the immutable executable path for local firewall checks.
func (r *Runner) CorePath() string { return r.singBoxPath }

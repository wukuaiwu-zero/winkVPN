package main

import (
	"context"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"sync"
	"syscall"
	"time"

	"winkvpn/windows/internal/assets"
	"winkvpn/windows/internal/gateway"
	"winkvpn/windows/internal/runner"
	"winkvpn/windows/internal/server"
	"winkvpn/windows/internal/storage"
	"winkvpn/windows/internal/tray"
	"winkvpn/windows/internal/window"
)

func main() {
	minimized := flag.Bool("minimized", false, "启动时静默最小化到系统托盘")
	noTray := flag.Bool("no-tray", false, "无托盘模式（控制台前台运行）")
	waitPort := flag.Bool("wait-port", false, "等待旧实例释放监听端口")
	flag.Parse()

	dataDir := storage.DefaultDataDir()
	_ = os.MkdirAll(dataDir, 0o755)
	logFile, err := os.OpenFile(filepath.Join(dataDir, "winkvpn.log"), os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err == nil {
		log.SetOutput(logFile)
		defer logFile.Close()
	}

	store, err := storage.NewStore(dataDir)
	if err != nil {
		log.Fatalf("初始化配置失败: %v", err)
	}
	st := store.Get()

	// If another instance is already listening on HTTPPort, just open its window and exit.
	addr := fmt.Sprintf("0.0.0.0:%d", st.HTTPPort)
	ln, err := net.Listen("tcp", addr)
	if err != nil && *waitPort {
		deadline := time.Now().Add(4 * time.Second)
		for err != nil && time.Now().Before(deadline) {
			time.Sleep(150 * time.Millisecond)
			ln, err = net.Listen("tcp", addr)
		}
	}
	if err != nil {
		if !*minimized {
			_ = window.Open(st.HTTPPort, dataDir)
		}
		return
	}

	singBoxPath, coreErr := assets.EnsureCore(dataDir)
	if coreErr != nil {
		log.Printf("警告: %v", coreErr)
	}

	run := runner.NewRunner(singBoxPath, dataDir)
	gw := gateway.NewManager()

	var tr *tray.Tray
	var onceShutdown sync.Once
	quitCh := make(chan struct{})

	var ctrl *server.Controller
	shutdown := func() {
		onceShutdown.Do(func() {
			if ctrl != nil {
				if err := ctrl.Shutdown(); err != nil {
					log.Printf("退出时网络清理失败: %v", err)
				}
			}
			if tr != nil {
				tr.Quit()
			}
			close(quitCh)
		})
	}

	ctrl = server.NewController(store, run, gw, func(running bool, node string) {
		if tr == nil {
			return
		}
		if running {
			tr.UpdateTooltip(fmt.Sprintf("WinkVPN - 加速中 (%s)", node))
		} else {
			tr.UpdateTooltip("WinkVPN - 未加速")
		}
	}, shutdown)

	automationCtx, stopAutomation := context.WithCancel(context.Background())
	defer stopAutomation()
	go ctrl.WatchConsole(automationCtx)

	httpSrv := &http.Server{
		Handler: ctrl.Handler(),
	}
	go func() {
		if err := httpSrv.Serve(ln); err != nil && err != http.ErrServerClosed {
			log.Printf("HTTP 服务异常: %v", err)
		}
	}()

	if !*noTray {
		go func() {
			if err := gateway.RepairLogonLimit(); err != nil {
				log.Print(err)
			}
		}()
		tr = tray.Start(tray.Callbacks{
			DataDir: dataDir,
			OnOpenWindow: func() {
				_ = window.Open(st.HTTPPort, dataDir)
			},
			OnToggleBoost: func() {
				ctrl.ToggleBoost()
			},
			IsBoosting: func() bool {
				return run.IsRunning()
			},
			IsAutoStart: func() bool {
				return gateway.IsAutoStartEnabled()
			},
			OnToggleAuto: func() {
				_ = gateway.SetAutoStart(!gateway.IsAutoStartEnabled())
			},
			OnExit: shutdown,
		})
	}

	if !*minimized && !*noTray {
		_ = window.Open(st.HTTPPort, dataDir)
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, syscall.SIGINT, syscall.SIGTERM)

	select {
	case <-sigCh:
		shutdown()
	case <-quitCh:
	}

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	_ = httpSrv.Shutdown(ctx)
}

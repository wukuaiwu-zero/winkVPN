//go:build windows

package tray

import (
	"log"
	"os"
	"path/filepath"
	"runtime"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

const (
	wmUser          = 0x0400
	wmTrayCallback  = wmUser + 1
	wmUpdateTooltip = wmUser + 2
	wmQuitTray      = wmUser + 3

	wmCommand       = 0x0111
	wmDestroy       = 0x0002
	wmLButtonUp     = 0x0202
	wmLButtonDblClk = 0x0203
	wmRButtonUp     = 0x0205
	wmNull          = 0x0000

	nimAdd    = 0x00000000
	nimModify = 0x00000001
	nimDelete = 0x00000002

	nifMessage = 0x00000001
	nifIcon    = 0x00000002
	nifTip     = 0x00000004

	imageIcon      = 1
	lrDefaultColor = 0x00000000
	lrLoadFromFile = 0x00000010

	smCxSmIcon     = 49
	smCySmIcon     = 50
	idiApplication = 32512
	msgfltAllow    = 1

	mfString    = 0x00000000
	mfChecked   = 0x00000008
	mfSeparator = 0x00000800

	tpmRightAlign  = 0x0008
	tpmBottomAlign = 0x0020

	cmdOpen      = 1001
	cmdToggle    = 1002
	cmdAutoStart = 1003
	cmdExit      = 1004
)

var (
	modUser32   = windows.NewLazySystemDLL("user32.dll")
	modShell32  = windows.NewLazySystemDLL("shell32.dll")
	modKernel32 = windows.NewLazySystemDLL("kernel32.dll")

	procGetModuleHandleW = modKernel32.NewProc("GetModuleHandleW")

	procRegisterClassExW   = modUser32.NewProc("RegisterClassExW")
	procCreateWindowExW    = modUser32.NewProc("CreateWindowExW")
	procDefWindowProcW     = modUser32.NewProc("DefWindowProcW")
	procDestroyWindow      = modUser32.NewProc("DestroyWindow")
	procPostQuitMessage    = modUser32.NewProc("PostQuitMessage")
	procPostMessageW       = modUser32.NewProc("PostMessageW")
	procGetMessageW        = modUser32.NewProc("GetMessageW")
	procTranslateMessage   = modUser32.NewProc("TranslateMessage")
	procDispatchMessageW   = modUser32.NewProc("DispatchMessageW")
	procLoadImageW                  = modUser32.NewProc("LoadImageW")
	procLoadIconW                   = modUser32.NewProc("LoadIconW")
	procGetSystemMetrics            = modUser32.NewProc("GetSystemMetrics")
	procRegisterWindowMessageW      = modUser32.NewProc("RegisterWindowMessageW")
	procChangeWindowMessageFilterEx = modUser32.NewProc("ChangeWindowMessageFilterEx")
	procCreatePopupMenu    = modUser32.NewProc("CreatePopupMenu")
	procDestroyMenu        = modUser32.NewProc("DestroyMenu")
	procAppendMenuW        = modUser32.NewProc("AppendMenuW")
	procTrackPopupMenu     = modUser32.NewProc("TrackPopupMenu")
	procGetCursorPos       = modUser32.NewProc("GetCursorPos")
	procSetForegroundWin   = modUser32.NewProc("SetForegroundWindow")
	procShellNotifyIconW   = modShell32.NewProc("Shell_NotifyIconW")
)

type wndClassExW struct {
	CbSize        uint32
	Style         uint32
	LpfnWndProc   uintptr
	CbClsExtra    int32
	CbWndExtra    int32
	HInstance     windows.Handle
	HIcon         windows.Handle
	HCursor       windows.Handle
	HbrBackground windows.Handle
	LpszMenuName  *uint16
	LpszClassName *uint16
	HIconSm       windows.Handle
}

type point struct {
	X int32
	Y int32
}

type msg struct {
	HWnd    windows.HWND
	Message uint32
	WParam  uintptr
	LParam  uintptr
	Time    uint32
	Pt      point
}

type notifyIconDataW struct {
	CbSize           uint32
	HWnd             windows.HWND
	UID              uint32
	UFlags           uint32
	UCallbackMessage uint32
	HIcon            windows.Handle
	SzTip            [128]uint16
	DwState          uint32
	DwStateMask      uint32
	SzInfo           [256]uint16
	UVersion         uint32
	SzInfoTitle      [64]uint16
	DwInfoFlags      uint32
	GuidItem         windows.GUID
	HBalloonIcon     windows.Handle
}

// Callbacks connects Win32 tray events to the WinkVPN application controller.
type Callbacks struct {
	DataDir        string
	OnOpenWindow   func()
	OnToggleBoost  func()
	IsBoosting     func() bool
	IsAutoStart    func() bool
	OnToggleAuto   func()
	OnExit         func()
}

// Tray wraps the Win32 system tray lifecycle.
type Tray struct {
	mu               sync.Mutex
	hwnd             windows.HWND
	hIcon            windows.Handle
	tooltip          string
	wmTaskbarCreated uint32
	done             chan struct{}
	cb               Callbacks
}

func Start(cb Callbacks) *Tray {
	t := &Tray{
		tooltip: "WinkVPN - Switch 加速",
		done:    make(chan struct{}),
		cb:      cb,
	}
	ready := make(chan struct{})
	go t.runLoop(ready)
	<-ready
	return t
}

func (t *Tray) UpdateTooltip(tip string) {
	t.mu.Lock()
	t.tooltip = tip
	hwnd := t.hwnd
	t.mu.Unlock()
	if hwnd != 0 {
		_, _, _ = procPostMessageW.Call(uintptr(hwnd), wmUpdateTooltip, 0, 0)
	}
}

func (t *Tray) Quit() {
	t.mu.Lock()
	hwnd := t.hwnd
	done := t.done
	t.mu.Unlock()
	if hwnd != 0 {
		_, _, _ = procPostMessageW.Call(uintptr(hwnd), wmQuitTray, 0, 0)
		if done != nil {
			select {
			case <-done:
			case <-time.After(600 * time.Millisecond):
			}
		}
	}
}

func (t *Tray) runLoop(ready chan struct{}) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	defer close(t.done)

	hInst, _, _ := procGetModuleHandleW.Call(0)
	className, _ := windows.UTF16PtrFromString("WinkVPNTrayClass")

	wndProc := syscall.NewCallback(func(hwnd windows.HWND, uMsg uint32, wParam, lParam uintptr) uintptr {
		return t.handleMsg(hwnd, uMsg, wParam, lParam)
	})

	wc := wndClassExW{
		CbSize:        uint32(unsafe.Sizeof(wndClassExW{})),
		LpfnWndProc:   wndProc,
		HInstance:     windows.Handle(hInst),
		LpszClassName: className,
	}
	atom, _, regErr := procRegisterClassExW.Call(uintptr(unsafe.Pointer(&wc)))
	if atom == 0 {
		log.Printf("托盘窗口类注册失败: %v", regErr)
	}

	winName, _ := windows.UTF16PtrFromString("WinkVPNTray")
	hwndRaw, _, createErr := procCreateWindowExW.Call(
		0,
		uintptr(unsafe.Pointer(className)),
		uintptr(unsafe.Pointer(winName)),
		0, 0, 0, 0, 0, 0, 0, hInst, 0,
	)
	hwnd := windows.HWND(hwndRaw)
	if hwnd == 0 {
		log.Printf("托盘消息窗口创建失败: %v", createErr)
		close(ready)
		return
	}

	tbName, _ := windows.UTF16PtrFromString("TaskbarCreated")
	tbMsg, _, _ := procRegisterWindowMessageW.Call(uintptr(unsafe.Pointer(tbName)))
	t.wmTaskbarCreated = uint32(tbMsg)
	if t.wmTaskbarCreated != 0 {
		if err := procChangeWindowMessageFilterEx.Find(); err == nil {
			_, _, _ = procChangeWindowMessageFilterEx.Call(uintptr(hwnd), uintptr(t.wmTaskbarCreated), msgfltAllow, 0)
		}
	}

	hIcon := t.loadIcon(windows.Handle(hInst))

	t.mu.Lock()
	t.hwnd = hwnd
	t.hIcon = hIcon
	tip := t.tooltip
	t.mu.Unlock()

	t.addIcon(hwnd, hIcon, tip)
	close(ready)

	var m msg
	for {
		ret, _, _ := procGetMessageW.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0)
		if int32(ret) <= 0 {
			break
		}
		_, _, _ = procTranslateMessage.Call(uintptr(unsafe.Pointer(&m)))
		_, _, _ = procDispatchMessageW.Call(uintptr(unsafe.Pointer(&m)))
	}
}

func (t *Tray) handleMsg(hwnd windows.HWND, uMsg uint32, wParam, lParam uintptr) uintptr {
	if t.wmTaskbarCreated != 0 && uMsg == t.wmTaskbarCreated {
		t.mu.Lock()
		tip := t.tooltip
		hIcon := t.hIcon
		t.mu.Unlock()
		t.addIcon(hwnd, hIcon, tip)
		return 0
	}

	switch uMsg {
	case wmTrayCallback:
		switch uint32(lParam) {
		case wmLButtonUp, wmLButtonDblClk:
			if t.cb.OnOpenWindow != nil {
				go t.cb.OnOpenWindow()
			}
		case wmRButtonUp:
			t.showContextMenu(hwnd)
		}
		return 0

	case wmCommand:
		id := uint32(wParam & 0xffff)
		switch id {
		case cmdOpen:
			if t.cb.OnOpenWindow != nil {
				go t.cb.OnOpenWindow()
			}
		case cmdToggle:
			if t.cb.OnToggleBoost != nil {
				go t.cb.OnToggleBoost()
			}
		case cmdAutoStart:
			if t.cb.OnToggleAuto != nil {
				go t.cb.OnToggleAuto()
			}
		case cmdExit:
			t.deleteIcon(hwnd)
			if t.cb.OnExit != nil {
				go t.cb.OnExit()
			}
			_, _, _ = procDestroyWindow.Call(uintptr(hwnd))
		}
		return 0

	case wmUpdateTooltip:
		t.mu.Lock()
		tip := t.tooltip
		hIcon := t.hIcon
		t.mu.Unlock()
		t.modifyIcon(hwnd, hIcon, tip)
		return 0

	case wmQuitTray:
		t.deleteIcon(hwnd)
		_, _, _ = procDestroyWindow.Call(uintptr(hwnd))
		return 0

	case wmDestroy:
		_, _, _ = procPostQuitMessage.Call(0)
		return 0
	}

	ret, _, _ := procDefWindowProcW.Call(uintptr(hwnd), uintptr(uMsg), wParam, lParam)
	return ret
}

func (t *Tray) showContextMenu(hwnd windows.HWND) {
	hMenu, _, _ := procCreatePopupMenu.Call()
	if hMenu == 0 {
		return
	}
	defer procDestroyMenu.Call(hMenu)

	appendItem := func(flags uintptr, id uintptr, label string) {
		if label == "" {
			_, _, _ = procAppendMenuW.Call(hMenu, flags, id, 0)
			return
		}
		ptr, _ := windows.UTF16PtrFromString(label)
		_, _, _ = procAppendMenuW.Call(hMenu, flags, id, uintptr(unsafe.Pointer(ptr)))
	}

	appendItem(mfString, cmdOpen, "打开控制窗口")

	boostLabel := "开启 NS 加速"
	if t.cb.IsBoosting != nil && t.cb.IsBoosting() {
		boostLabel = "停止 NS 加速"
	}
	appendItem(mfString, cmdToggle, boostLabel)

	autoFlags := uintptr(mfString)
	if t.cb.IsAutoStart != nil && t.cb.IsAutoStart() {
		autoFlags |= mfChecked
	}
	appendItem(autoFlags, cmdAutoStart, "开机静默自启")
	appendItem(mfSeparator, 0, "")
	appendItem(mfString, cmdExit, "退出 WinkVPN")

	var pt point
	_, _, _ = procGetCursorPos.Call(uintptr(unsafe.Pointer(&pt)))
	_, _, _ = procSetForegroundWin.Call(uintptr(hwnd))
	_, _, _ = procTrackPopupMenu.Call(
		hMenu,
		tpmRightAlign|tpmBottomAlign,
		uintptr(pt.X),
		uintptr(pt.Y),
		0,
		uintptr(hwnd),
		0,
	)
	_, _, _ = procPostMessageW.Call(uintptr(hwnd), wmNull, 0, 0)
}

func (t *Tray) loadIcon(hInst windows.Handle) windows.Handle {
	cxRaw, _, _ := procGetSystemMetrics.Call(smCxSmIcon)
	cyRaw, _, _ := procGetSystemMetrics.Call(smCySmIcon)
	cx, cy := int32(cxRaw), int32(cyRaw)
	if cx <= 0 || cy <= 0 {
		cx, cy = 16, 16
	}

	// 1. Load embedded PE icon resource ID 1 directly (zero disk I/O).
	if hInst != 0 {
		h, _, _ := procLoadImageW.Call(
			uintptr(hInst),
			1,
			imageIcon,
			uintptr(cx), uintptr(cy),
			lrDefaultColor,
		)
		if h != 0 {
			return windows.Handle(h)
		}
	}

	// 2. Fallback to writing winkvpn.ico to DataDir and loading from file.
	if t.cb.DataDir != "" {
		_ = os.MkdirAll(t.cb.DataDir, 0o755)
		icoPath := filepath.Join(t.cb.DataDir, "winkvpn.ico")
		if err := os.WriteFile(icoPath, BuildIconICO(), 0o644); err == nil {
			p, _ := windows.UTF16PtrFromString(icoPath)
			h, _, _ := procLoadImageW.Call(
				0,
				uintptr(unsafe.Pointer(p)),
				imageIcon,
				uintptr(cx), uintptr(cy),
				lrLoadFromFile,
			)
			if h != 0 {
				return windows.Handle(h)
			}
		}
	}

	// 3. Final fallback to default Windows application icon so HIcon is never 0.
	h, _, err := procLoadIconW.Call(0, idiApplication)
	if h != 0 {
		log.Printf("托盘自定义图标加载失败，已回退至系统默认图标")
		return windows.Handle(h)
	}
	log.Printf("托盘图标加载失败: %v", err)
	return 0
}

func (t *Tray) addIcon(hwnd windows.HWND, hIcon windows.Handle, tip string) {
	nid := makeNID(hwnd, hIcon, tip)
	var lastErr error
	for i := 0; i < 5; i++ {
		ret, _, err := procShellNotifyIconW.Call(nimAdd, uintptr(unsafe.Pointer(&nid)))
		if ret != 0 {
			log.Printf("系统托盘图标已注册 (attempt=%d)", i+1)
			return
		}
		lastErr = err
		time.Sleep(250 * time.Millisecond)
	}
	log.Printf("系统托盘图标注册失败: %v", lastErr)
}

func (t *Tray) modifyIcon(hwnd windows.HWND, hIcon windows.Handle, tip string) {
	nid := makeNID(hwnd, hIcon, tip)
	_, _, _ = procShellNotifyIconW.Call(nimModify, uintptr(unsafe.Pointer(&nid)))
}

func (t *Tray) deleteIcon(hwnd windows.HWND) {
	nid := notifyIconDataW{
		CbSize: uint32(unsafe.Sizeof(notifyIconDataW{})),
		HWnd:   hwnd,
		UID:    1,
	}
	_, _, _ = procShellNotifyIconW.Call(nimDelete, uintptr(unsafe.Pointer(&nid)))
}

func makeNID(hwnd windows.HWND, hIcon windows.Handle, tip string) notifyIconDataW {
	nid := notifyIconDataW{
		CbSize:           uint32(unsafe.Sizeof(notifyIconDataW{})),
		HWnd:             hwnd,
		UID:              1,
		UFlags:           nifMessage | nifIcon | nifTip,
		UCallbackMessage: wmTrayCallback,
		HIcon:            hIcon,
	}
	u16, _ := windows.UTF16FromString(tip)
	copy(nid.SzTip[:127], u16)
	return nid
}

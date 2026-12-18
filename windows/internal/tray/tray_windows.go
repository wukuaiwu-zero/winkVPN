//go:build windows

package tray

import (
	"os"
	"path/filepath"
	"runtime"
	"sync"
	"syscall"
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
	lrLoadFromFile = 0x00000010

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
	procLoadImageW         = modUser32.NewProc("LoadImageW")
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
	mu      sync.Mutex
	hwnd    windows.HWND
	hIcon   windows.Handle
	tooltip string
	cb      Callbacks
}

func Start(cb Callbacks) *Tray {
	t := &Tray{
		tooltip: "WinkVPN - Switch 加速",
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
	t.mu.Unlock()
	if hwnd != 0 {
		_, _, _ = procPostMessageW.Call(uintptr(hwnd), wmQuitTray, 0, 0)
	}
}

func (t *Tray) runLoop(ready chan struct{}) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()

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
	_, _, _ = procRegisterClassExW.Call(uintptr(unsafe.Pointer(&wc)))

	winName, _ := windows.UTF16PtrFromString("WinkVPNTray")
	hwndRaw, _, _ := procCreateWindowExW.Call(
		0,
		uintptr(unsafe.Pointer(className)),
		uintptr(unsafe.Pointer(winName)),
		0, 0, 0, 0, 0, 0, 0, hInst, 0,
	)
	hwnd := windows.HWND(hwndRaw)

	hIcon := t.loadIcon()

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

func (t *Tray) loadIcon() windows.Handle {
	if t.cb.DataDir != "" {
		_ = os.MkdirAll(t.cb.DataDir, 0o755)
		icoPath := filepath.Join(t.cb.DataDir, "winkvpn.ico")
		_ = os.WriteFile(icoPath, BuildIconICO(), 0o644)
		p, _ := windows.UTF16PtrFromString(icoPath)
		h, _, _ := procLoadImageW.Call(
			0,
			uintptr(unsafe.Pointer(p)),
			imageIcon,
			32, 32,
			lrLoadFromFile,
		)
		if h != 0 {
			return windows.Handle(h)
		}
	}
	return 0
}

func (t *Tray) addIcon(hwnd windows.HWND, hIcon windows.Handle, tip string) {
	nid := makeNID(hwnd, hIcon, tip)
	_, _, _ = procShellNotifyIconW.Call(nimAdd, uintptr(unsafe.Pointer(&nid)))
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

//go:build windows

package runner

import (
	"fmt"
	"os/exec"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

func configureHiddenProc(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{
		HideWindow:    true,
		CreationFlags: 0x08000000, // CREATE_NO_WINDOW
	}
}

// Give the core its own signal target. Closing the last job handle also
// terminates this child if WinkVPN itself is killed.
func startCore(cmd *exec.Cmd) (func(), error) {
	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return nil, err
	}
	release := func() { _ = windows.CloseHandle(job) }
	var limits windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	limits.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err := windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation,
		uintptr(unsafe.Pointer(&limits)), uint32(unsafe.Sizeof(limits))); err != nil {
		release()
		return nil, err
	}
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: windows.CREATE_NEW_PROCESS_GROUP}
	if err := cmd.Start(); err != nil {
		release()
		return nil, err
	}
	process, err := windows.OpenProcess(windows.PROCESS_SET_QUOTA|windows.PROCESS_TERMINATE, false, uint32(cmd.Process.Pid))
	if err == nil {
		err = windows.AssignProcessToJobObject(job, process)
		_ = windows.CloseHandle(process)
	}
	if err != nil {
		release()
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		return nil, fmt.Errorf("无法托管 sing-box 进程: %w", err)
	}
	return release, nil
}

var consoleSignal sync.Mutex

func interruptCore(cmd *exec.Cmd) error {
	consoleSignal.Lock()
	defer consoleSignal.Unlock()
	pid := uint32(cmd.Process.Pid)
	// A console build already shares the child's console. A windowsgui
	// build must attach briefly to send CTRL_BREAK to just the child's group.
	kernel := windows.NewLazySystemDLL("kernel32.dll")
	ok, _, err := kernel.NewProc("AttachConsole").Call(uintptr(pid))
	if ok != 0 {
		defer kernel.NewProc("FreeConsole").Call()
	} else if err != windows.ERROR_ACCESS_DENIED {
		return err
	}
	return windows.GenerateConsoleCtrlEvent(windows.CTRL_BREAK_EVENT, pid)
}

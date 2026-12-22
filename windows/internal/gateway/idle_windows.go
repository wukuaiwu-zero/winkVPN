package gateway

import (
	"golang.org/x/sys/windows"
	"time"
	"unsafe"
)

var getLastInput = windows.NewLazySystemDLL("user32.dll").NewProc("GetLastInputInfo")
var getTick64 = windows.NewLazySystemDLL("kernel32.dll").NewProc("GetTickCount64")
var powerInfo = modPowrprof.NewProc("CallNtPowerInformation")

// Reject on unknown idle time, media/display requests or any system execution request.
func SafeToSleep() bool {
	var input struct{ Size, Tick uint32 }
	input.Size = uint32(unsafe.Sizeof(input))
	ok, _, _ := getLastInput.Call(uintptr(unsafe.Pointer(&input)))
	if ok == 0 {
		return false
	}
	ticks, _, _ := getTick64.Call()
	if time.Duration(uint32(ticks)-input.Tick)*time.Millisecond < 5*time.Minute {
		return false
	}
	var state uint32
	status, _, _ := powerInfo.Call(16, 0, 0, uintptr(unsafe.Pointer(&state)), unsafe.Sizeof(state))
	return status == 0 && state&0xf == 0
}

//go:build windows

package launcher

import (
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"
)

var (
	user32                    = syscall.NewLazyDLL("user32.dll")
	procEnumWindows           = user32.NewProc("EnumWindows")
	procGetWindowThreadProcID = user32.NewProc("GetWindowThreadProcessId")
	procIsWindow              = user32.NewProc("IsWindow")
	procIsWindowVisible       = user32.NewProc("IsWindowVisible")
	procIsIconic              = user32.NewProc("IsIconic")
	procGetWindowTextW        = user32.NewProc("GetWindowTextW")
	procGetClassNameW         = user32.NewProc("GetClassNameW")
	procSetWindowTextW        = user32.NewProc("SetWindowTextW")
	procMoveWindow            = user32.NewProc("MoveWindow")
	procSetWindowPos          = user32.NewProc("SetWindowPos")
	procGetWindowRect         = user32.NewProc("GetWindowRect")
	procGetForegroundWindow   = user32.NewProc("GetForegroundWindow")
	procSetForegroundWindow   = user32.NewProc("SetForegroundWindow")
	procAttachThreadInput     = user32.NewProc("AttachThreadInput")
	procShowWindow            = user32.NewProc("ShowWindow")
	procSystemParametersInfoW = user32.NewProc("SystemParametersInfoW")
	procPostMessageW          = user32.NewProc("PostMessageW")
)

const (
	swHide           = 0
	swShowNoActivate = 4
	swShow           = 5
	swRestore        = 9
	spiGetWorkArea   = 0x0030
	wmClose          = 0x0010
	swpNoSize        = 0x0001
	swpNoMove        = 0x0002
	swpNoZOrder      = 0x0004
	swpNoActivate    = 0x0010
	swpShowWindow    = 0x0040
	hwndTopMost      = ^uintptr(0)
	hwndNoTopMost    = ^uintptr(1)
)

type rect struct {
	Left, Top, Right, Bottom int32
}

var (
	enumWinMu            sync.Mutex
	findWinTargetPID     uint32
	findWinIncludeHidden bool
	findWinPrimary       uintptr
	findWinFallback      uintptr
	findWinCallback      = syscall.NewCallback(enumFindMainWindowProc)
)

func enumFindMainWindowProc(hwnd uintptr, _ uintptr) uintptr {
	if !findWinIncludeHidden {
		vis, _, _ := procIsWindowVisible.Call(hwnd)
		if vis == 0 {
			return 1
		}
	}
	var wpid uint32
	_, _, _ = procGetWindowThreadProcID.Call(hwnd, uintptr(unsafe.Pointer(&wpid)))
	if wpid != findWinTargetPID {
		return 1
	}
	var clsBuf [64]uint16
	n, _, _ := procGetClassNameW.Call(hwnd, uintptr(unsafe.Pointer(&clsBuf[0])), uintptr(len(clsBuf)))
	cls := ""
	if n > 0 {
		cls = syscall.UTF16ToString(clsBuf[:n])
	}
	lowCls := strings.ToLower(cls)
	if strings.Contains(lowCls, "nroclient") {
		findWinPrimary = hwnd
		return 0
	}
	if strings.Contains(lowCls, "ime") || strings.Contains(lowCls, "tooltip") {
		return 1
	}
	if findWinFallback == 0 {
		var r rect
		if ok, _, _ := procGetWindowRect.Call(hwnd, uintptr(unsafe.Pointer(&r))); ok != 0 {
			if (r.Right-r.Left) >= 100 && (r.Bottom-r.Top) >= 80 {
				findWinFallback = hwnd
			}
		}
	}
	return 1
}

func findWindowByPID(pid uint32, includeHidden bool) uintptr {
	if pid == 0 {
		return 0
	}
	enumWinMu.Lock()
	defer enumWinMu.Unlock()
	findWinTargetPID = pid
	findWinIncludeHidden = includeHidden
	findWinPrimary = 0
	findWinFallback = 0
	_, _, _ = procEnumWindows.Call(findWinCallback, 0)
	if findWinPrimary != 0 {
		return findWinPrimary
	}
	return findWinFallback
}

func FindAnyMainWindowByPID(pid uint32) uintptr {
	if h := findWindowByPID(pid, false); h != 0 {
		return h
	}
	return findWindowByPID(pid, true)
}

func IsWindowValid(hwnd uintptr) bool {
	if hwnd == 0 {
		return false
	}
	r, _, _ := procIsWindow.Call(hwnd)
	return r != 0
}

func IsWindowVisible(hwnd uintptr) bool {
	if !IsWindowValid(hwnd) {
		return false
	}
	r, _, _ := procIsWindowVisible.Call(hwnd)
	return r != 0
}

func SetWindowTitle(hwnd uintptr, title string) {
	if !IsWindowValid(hwnd) {
		return
	}
	p, err := syscall.UTF16PtrFromString(title)
	if err != nil {
		return
	}
	_, _, _ = procSetWindowTextW.Call(hwnd, uintptr(unsafe.Pointer(p)))
}

func HideWindow(hwnd uintptr) bool {
	if !IsWindowValid(hwnd) {
		return false
	}
	_, _, _ = procShowWindow.Call(hwnd, swHide)
	return !IsWindowVisible(hwnd)
}

func ShowWindow(hwnd uintptr) bool {
	if !IsWindowValid(hwnd) {
		return false
	}
	if iconic, _, _ := procIsIconic.Call(hwnd); iconic != 0 {
		_, _, _ = procShowWindow.Call(hwnd, swRestore)
	} else if !IsWindowVisible(hwnd) {
		_, _, _ = procShowWindow.Call(hwnd, swShowNoActivate)
	}
	flags := uintptr(swpNoMove | swpNoSize | swpNoActivate | swpShowWindow)
	_, _, _ = procSetWindowPos.Call(hwnd, hwndTopMost, 0, 0, 0, 0, flags)
	_, _, _ = procSetWindowPos.Call(hwnd, hwndNoTopMost, 0, 0, 0, 0, flags)
	return IsWindowVisible(hwnd)
}

func ArrangeGrid(hwnds []uintptr, w, h int) int {
	valid := make([]uintptr, 0, len(hwnds))
	for _, hwnd := range hwnds {
		if IsWindowValid(hwnd) && IsWindowVisible(hwnd) {
			valid = append(valid, hwnd)
		}
	}
	if len(valid) == 0 {
		return 0
	}
	var wa rect
	_, _, _ = procSystemParametersInfoW.Call(spiGetWorkArea, 0, uintptr(unsafe.Pointer(&wa)), 0)
	areaW := int(wa.Right - wa.Left)
	if areaW <= 0 {
		areaW = 1920
	}
	if w <= 0 {
		w = 480
	}
	if h <= 0 {
		h = 320
	}
	// Đo đúng kích thước khung ngoài (outer rect) của cửa sổ game để xếp lưới không cắt/bóp nội dung.
	cellW, cellH := 0, 0
	for _, hwnd := range valid {
		var r rect
		if ok, _, _ := procGetWindowRect.Call(hwnd, uintptr(unsafe.Pointer(&r))); ok != 0 {
			ow := int(r.Right - r.Left)
			oh := int(r.Bottom - r.Top)
			if ow > cellW {
				cellW = ow
			}
			if oh > cellH {
				cellH = oh
			}
		}
	}
	if cellW < w {
		cellW = w + 16
	}
	if cellH < h {
		cellH = h + 39
	}
	cols := areaW / cellW
	if cols < 1 {
		cols = 1
	}
	arranged := 0
	flags := uintptr(swpNoSize | swpNoZOrder | swpNoActivate)
	for i, hwnd := range valid {
		x := int(wa.Left) + (i%cols)*cellW
		y := int(wa.Top) + (i/cols)*cellH
		if r, _, _ := procSetWindowPos.Call(hwnd, 0, uintptr(x), uintptr(y), 0, 0, flags); r != 0 {
			arranged++
		}
	}
	return arranged
}

func bindLaunchedWindow(pid uint32, title string, hideOnReady bool, onReady func(uint32, uintptr)) {
	deadline := time.Now().Add(15 * time.Second)
	for time.Now().Before(deadline) {
		if !IsProcessAlive(pid) {
			return
		}
		if hwnd := FindAnyMainWindowByPID(pid); hwnd != 0 {
			SetWindowTitle(hwnd, title)
			if hideOnReady {
				HideWindow(hwnd)
			}
			if onReady != nil {
				onReady(pid, hwnd)
			}
			return
		}
		time.Sleep(120 * time.Millisecond)
	}
}

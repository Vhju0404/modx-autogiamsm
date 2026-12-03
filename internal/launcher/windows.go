//go:build windows

package launcher

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"
	"unsafe"

	"auto-giam-sm/internal/model"
)

var (
	kernel32                     = syscall.NewLazyDLL("kernel32.dll")
	procCreateMutexW             = kernel32.NewProc("CreateMutexW")
	procCreateJobObjectW         = kernel32.NewProc("CreateJobObjectW")
	procSetInformationJobObject  = kernel32.NewProc("SetInformationJobObject")
	procAssignProcessToJobObject = kernel32.NewProc("AssignProcessToJobObject")
	procGetModuleHandleW         = kernel32.NewProc("GetModuleHandleW")
	procGetCurrentThreadId       = kernel32.NewProc("GetCurrentThreadId")

	psapi                    = syscall.NewLazyDLL("psapi.dll")
	procGetProcessMemoryInfo = psapi.NewProc("GetProcessMemoryInfo")
	procEmptyWorkingSet      = psapi.NewProc("EmptyWorkingSet")

	lastOpenWinAt atomic.Int64
	jobOnce       sync.Once
	killJobHandle uintptr
	jobInitErr    error
)

const (
	processQueryLimitedInfo           = 0x1000
	processQueryInformation           = 0x0400
	processVMRead                     = 0x0010
	processSetQuota                   = 0x0100
	processTerminate                  = 0x0001
	errorAlreadyExists                = syscall.Errno(183)
	jobObjectExtendedLimitInformation = 9
	jobObjectLimitKillOnJobClose      = 0x00002000
)

type jobObjectBasicLimitInformation struct {
	PerProcessUserTimeLimit, PerJobUserTimeLimit int64
	LimitFlags                                   uint32
	MinimumWorkingSetSize, MaximumWorkingSetSize uintptr
	ActiveProcessLimit                           uint32
	Affinity                                     uintptr
	PriorityClass, SchedulingClass               uint32
}

type ioCounters struct {
	ReadOperationCount, WriteOperationCount, OtherOperationCount uint64
	ReadTransferCount, WriteTransferCount, OtherTransferCount    uint64
}

type jobObjectExtendedLimitInfo struct {
	BasicLimitInformation                    jobObjectBasicLimitInformation
	IoInfo                                   ioCounters
	ProcessMemoryLimit, JobMemoryLimit       uintptr
	PeakProcessMemoryUsed, PeakJobMemoryUsed uintptr
}

type processMemoryCounters struct {
	CB                                                 uint32
	PageFaultCount                                     uint32
	PeakWorkingSetSize, WorkingSetSize                 uintptr
	QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage       uintptr
	QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage uintptr
	PagefileUsage, PeakPagefileUsage                   uintptr
}

func AcquireSingleInstance(name string) (uintptr, bool, error) {
	p, err := syscall.UTF16PtrFromString(name)
	if err != nil {
		return 0, false, err
	}
	h, _, lastErr := procCreateMutexW.Call(0, 0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return 0, false, fmt.Errorf("CreateMutexW: %w", lastErr)
	}
	if errno, ok := lastErr.(syscall.Errno); ok && errno == errorAlreadyExists {
		_ = syscall.CloseHandle(syscall.Handle(h))
		return 0, false, nil
	}
	return h, true, nil
}

func ReleaseSingleInstance(h uintptr) {
	if h != 0 {
		_ = syscall.CloseHandle(syscall.Handle(h))
	}
}

func BindProcessToKillOnCloseJob(pid int) {
	if pid <= 0 {
		return
	}
	jobOnce.Do(func() {
		hJob, _, lastErr := procCreateJobObjectW.Call(0, 0)
		if hJob == 0 {
			jobInitErr = lastErr
			return
		}
		var info jobObjectExtendedLimitInfo
		info.BasicLimitInformation.LimitFlags = jobObjectLimitKillOnJobClose
		r, _, setErr := procSetInformationJobObject.Call(hJob, jobObjectExtendedLimitInformation, uintptr(unsafe.Pointer(&info)), unsafe.Sizeof(info))
		if r == 0 {
			_ = syscall.CloseHandle(syscall.Handle(hJob))
			jobInitErr = setErr
			return
		}
		killJobHandle = hJob
	})
	if jobInitErr != nil || killJobHandle == 0 {
		return
	}
	hProc, err := syscall.OpenProcess(processSetQuota|processTerminate, false, uint32(pid))
	if err != nil {
		return
	}
	defer syscall.CloseHandle(hProc)
	_, _, _ = procAssignProcessToJobObject.Call(killJobHandle, uintptr(hProc))
}

func OpenAppWindow(url string) error {
	if !strings.HasPrefix(url, "http://") && !strings.HasPrefix(url, "https://") {
		return errors.New("url không hợp lệ")
	}
	now := time.Now().UnixMilli()
	prev := lastOpenWinAt.Load()
	if now-prev < 700 || !lastOpenWinAt.CompareAndSwap(prev, now) {
		return nil
	}
	pf, pf86, localApp := os.Getenv("ProgramFiles"), os.Getenv("ProgramFiles(x86)"), os.Getenv("LOCALAPPDATA")
	candidates := []string{
		filepath.Join(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf86, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(localApp, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
	}
	for _, exe := range candidates {
		if exe == "" {
			continue
		}
		if info, err := os.Stat(exe); err == nil && !info.IsDir() {
			cmd := exec.Command(exe, "--app="+url, "--window-size=1280,720", "--disable-extensions")
			if err := cmd.Start(); err == nil {
				go func() { _ = cmd.Wait() }()
				return nil
			}
		}
	}
	cmd := exec.Command("rundll32.exe", "url.dll,FileProtocolHandler", url)
	if err := cmd.Start(); err != nil {
		return err
	}
	go func() { _ = cmd.Wait() }()
	return nil
}

func ResolveGameExePath(raw string) (string, error) {
	p := strings.TrimSpace(raw)
	if p == "" {
		p = `game\Dragonboy_vn_v231.exe`
	}
	if !filepath.IsAbs(p) {
		wd, _ := os.Getwd()
		exe, _ := os.Executable()
		exeDir := filepath.Dir(exe)
		for _, root := range []string{exeDir, wd, filepath.Dir(exeDir)} {
			if root == "" {
				continue
			}
			cand := filepath.Join(root, p)
			if info, err := os.Stat(cand); err == nil && !info.IsDir() {
				p = cand
				break
			}
		}
	}
	info, err := os.Stat(p)
	if err != nil || info.IsDir() {
		return "", fmt.Errorf("không tìm thấy file game: %s", p)
	}
	return p, nil
}

func BuildLaunchArgs(acc model.Account, cfg model.AppSettings, ipcPort int, autoEnabled bool) []string {
	sv := model.FindServer(acc.ServerID)
	effPower := acc.TargetPower
	if effPower <= 0 {
		effPower = cfg.TargetPower
	}
	effMap := acc.ResolveTargetMap(cfg.TargetMap)
	args := make([]string, 0, 56)
	if cfg.HeadlessMode {
		args = append(args, "-batchmode", "-nographics")
	}
	args = append(args,
		"-nolog",
		"--id", acc.ID,
		"--user", acc.Username,
		"--host", sv.Host,
		"--port", strconv.Itoa(sv.Port),
		"--sv-name", sv.Name,
		"--sv-index", strconv.Itoa(sv.Index),
		"--ipc", strconv.Itoa(ipcPort),
		"--auto", boolArg(autoEnabled),
		"--role", model.NormalizeRole(acc.Role),
		"--target-map", strconv.Itoa(effMap),
		"--target-zone", strconv.Itoa(cfg.TargetZone),
		"--kep-x", strconv.Itoa(cfg.KepX),
		"--kep-y", strconv.Itoa(cfg.KepY),
		"--kep-anti-afk", cfg.KepAntiAfkMode,
		"--kep-auto-bean", boolArg(cfg.KepAutoEatBean),
		"--kep-ask-bean", boolArg(cfg.KepAutoAskClanBean),
		"--kep-use-yardat", boolArg(cfg.KepUseYardat),
		"--kep-fast-future", boolArg(cfg.KepFastFuture),
		"--victim-mode", cfg.VictimMode,
		"--victim-x", strconv.Itoa(cfg.VictimX),
		"--victim-y", strconv.Itoa(cfg.VictimY),
		"--victim-hug-mob", boolArg(cfg.VictimHugMobIfIdle),
		"--victim-use-yardat", boolArg(cfg.VictimUseYardat),
		"--victim-pick-gold", boolArg(cfg.VictimAutoPickGold),
		"--victim-fallback-sec", strconv.Itoa(cfg.VictimFallbackHomeSec),
		"--target-power", strconv.FormatInt(effPower, 10),
		"--fast-future", boolArg(cfg.FastFutureShip),
		"--use-capsule", boolArg(cfg.UseCapsule),
		"--auto-captcha", boolArg(cfg.AutoCaptchaEnabled),
		"--boss-dodge", boolArg(cfg.BossDodgeEnabled),
		"--black-screen", boolArg(cfg.BlackScreenMode),
		"--reduce-gfx", boolArg(cfg.ReduceGfx),
		"--map-delay", strconv.Itoa(cfg.MapDelayMs),
		"--w", strconv.Itoa(cfg.WindowWidth),
		"--h", strconv.Itoa(cfg.WindowHeight),
		"--fps", strconv.Itoa(cfg.TargetFps),
		"--game-speed", strconv.FormatFloat(cfg.GameSpeed, 'f', 1, 64),
		"--show-hud", boolArg(cfg.ShowHud),
		"--privacy", boolArg(cfg.PrivacyMode),
	)
	if acc.UseProxy && strings.TrimSpace(acc.Proxy) != "" {
		args = append(args, "--proxy", strings.TrimSpace(acc.Proxy))
	}
	return args
}

func FormatWindowTitle(acc model.Account, privacy bool) string {
	sv := model.FindServer(acc.ServerID)
	roleTag := "Giảm SM"
	if acc.IsKep() {
		roleTag = "Acc Kẹp"
	}
	user := acc.Username
	if privacy {
		user = "***"
	}
	return fmt.Sprintf("%s - %s [%s]", user, sv.Name, roleTag)
}

func StartGame(ctx context.Context, acc model.Account, cfg model.AppSettings, ipcPort int, autoEnabled bool, hideOnReady bool, onWindowReady func(pid uint32, hwnd uintptr)) (uint32, error) {
	if ctx != nil && ctx.Err() != nil {
		return 0, ctx.Err()
	}
	exePath, err := ResolveGameExePath(cfg.GameExePath)
	if err != nil {
		return 0, err
	}
	cmd := exec.Command(exePath, BuildLaunchArgs(acc, cfg, ipcPort, autoEnabled)...)
	cmd.Dir = filepath.Dir(exePath)
	if err := cmd.Start(); err != nil {
		return 0, fmt.Errorf("lỗi khởi động game: %w", err)
	}
	pid := uint32(cmd.Process.Pid)
	go func() { _ = cmd.Wait() }()
	BindProcessToKillOnCloseJob(int(pid))

	title := FormatWindowTitle(acc, cfg.PrivacyMode)
	if !cfg.HeadlessMode {
		go bindLaunchedWindow(pid, title, hideOnReady, onWindowReady)
	}
	return pid, nil
}

func IsProcessAlive(pid uint32) bool {
	if pid == 0 {
		return false
	}
	h, err := syscall.OpenProcess(processQueryLimitedInfo, false, pid)
	if err != nil {
		return false
	}
	defer syscall.CloseHandle(h)
	var code uint32
	if err := syscall.GetExitCodeProcess(h, &code); err != nil {
		return false
	}
	return code == 259
}

func KillProcess(pid uint32) {
	if pid == 0 {
		return
	}
	h, err := syscall.OpenProcess(processTerminate, false, pid)
	if err != nil {
		return
	}
	defer syscall.CloseHandle(h)
	_ = syscall.TerminateProcess(h, 1)
}

func EmptyWorkingSet(pid uint32) {
	if pid == 0 {
		return
	}
	h, err := syscall.OpenProcess(processQueryInformation|processSetQuota, false, pid)
	if err != nil {
		return
	}
	defer syscall.CloseHandle(h)
	_, _, _ = procEmptyWorkingSet.Call(uintptr(h))
}

func GetProcessMemoryMB(pid uint32) int {
	if pid == 0 {
		return 0
	}
	h, err := syscall.OpenProcess(processQueryInformation|processVMRead, false, pid)
	if err != nil {
		h, err = syscall.OpenProcess(processQueryLimitedInfo, false, pid)
		if err != nil {
			return 0
		}
	}
	defer syscall.CloseHandle(h)
	var pmc processMemoryCounters
	pmc.CB = uint32(unsafe.Sizeof(pmc))
	if r, _, _ := procGetProcessMemoryInfo.Call(uintptr(h), uintptr(unsafe.Pointer(&pmc)), uintptr(pmc.CB)); r == 0 {
		return 0
	}
	return int(pmc.WorkingSetSize / (1024 * 1024))
}

func boolArg(v bool) string {
	if v {
		return "1"
	}
	return "0"
}

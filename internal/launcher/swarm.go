//go:build windows

package launcher

import (
	"bufio"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"syscall"
	"time"

	"auto-giam-sm/internal/model"
)

// SwarmDaemon quản lý 1 tiến trình Rust IOCP duy nhất (game\nro-swarm.exe --daemon)
// gánh hàng chục/trăm tài khoản treo ngầm (~0.5–1.5 MB RAM/acc, 0 cửa sổ, 0 GDI).
type SwarmDaemon struct {
	mu      sync.Mutex
	cmd     *exec.Cmd
	stdin   io.WriteCloser
	pid     uint32
	running bool
	active  map[string]bool
	onExit  func(accountID, reason string)
	readyCh chan struct{}
}

func NewSwarmDaemon(onAccountExit func(accountID, reason string)) *SwarmDaemon {
	return &SwarmDaemon{
		active: make(map[string]bool),
		onExit: onAccountExit,
	}
}

func ResolveSwarmExe(gameExePath string) (string, string) {
	dir := filepath.Dir(gameExePath)
	if dir == "" || dir == "." {
		dir = "game"
	}
	if !filepath.IsAbs(dir) {
		if wd, err := os.Getwd(); err == nil {
			cand := filepath.Join(wd, dir, "nro-swarm.exe")
			if _, err := os.Stat(cand); err == nil {
				return cand, filepath.Join(wd, dir, "assets", "files", "res")
			}
		}
		if selfExe, err := os.Executable(); err == nil {
			cand := filepath.Join(filepath.Dir(selfExe), dir, "nro-swarm.exe")
			if _, err := os.Stat(cand); err == nil {
				return cand, filepath.Join(filepath.Dir(selfExe), dir, "assets", "files", "res")
			}
		}
	}
	return filepath.Join(dir, "nro-swarm.exe"), filepath.Join(dir, "assets", "files", "res")
}

func IsSwarmAvailable(gameExePath string) bool {
	exe, _ := ResolveSwarmExe(gameExePath)
	st, err := os.Stat(exe)
	return err == nil && !st.IsDir()
}

func (d *SwarmDaemon) IsAccountActive(accountID string) bool {
	d.mu.Lock()
	defer d.mu.Unlock()
	return d.running && d.active[accountID]
}

func (d *SwarmDaemon) PID() uint32 {
	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running {
		return 0
	}
	return d.pid
}

func (d *SwarmDaemon) ActiveCount() int {
	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running {
		return 0
	}
	return len(d.active)
}

func (d *SwarmDaemon) ensureStartedLocked(gameExePath string) error {
	if d.running && d.pid > 0 && IsProcessAlive(d.pid) {
		return nil
	}
	exe, resDir := ResolveSwarmExe(gameExePath)
	if _, err := os.Stat(exe); err != nil {
		return fmt.Errorf("không tìm thấy %s", exe)
	}
	cmd := exec.Command(exe, "--daemon", "--assets", resDir)
	cmd.Dir = filepath.Dir(exe)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}

	stdin, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		_ = stdin.Close()
		return err
	}
	if err := cmd.Start(); err != nil {
		_ = stdin.Close()
		return err
	}

	pid := uint32(cmd.Process.Pid)
	BindProcessToKillOnCloseJob(int(pid))
	d.cmd = cmd
	d.stdin = stdin
	d.pid = pid
	d.running = true
	d.active = make(map[string]bool)
	ready := make(chan struct{})
	d.readyCh = ready
	go d.readLoop(cmd, stdout, ready)
	return nil
}

type daemonEventMsg struct {
	Ev        string `json:"ev"`
	PID       uint32 `json:"pid"`
	AccountID string `json:"account_id"`
	Reason    string `json:"reason"`
}

func (d *SwarmDaemon) readLoop(cmd *exec.Cmd, stdout io.ReadCloser, ready chan struct{}) {
	readyClosed := false
	closeReady := func() {
		if !readyClosed {
			readyClosed = true
			close(ready)
		}
	}
	sc := bufio.NewScanner(stdout)
	sc.Buffer(make([]byte, 0, 16*1024), 256*1024)
	for sc.Scan() {
		line := strings.TrimSpace(sc.Text())
		if line == "" {
			continue
		}
		var ev daemonEventMsg
		if err := json.Unmarshal([]byte(line), &ev); err != nil {
			continue
		}
		switch ev.Ev {
		case "ready":
			closeReady()
		case "stopped":
			d.mu.Lock()
			wasActive := d.active[ev.AccountID]
			delete(d.active, ev.AccountID)
			cb := d.onExit
			d.mu.Unlock()
			if wasActive && cb != nil {
				cb(ev.AccountID, ev.Reason)
			}
		}
	}
	closeReady()
	_ = cmd.Wait()

	d.mu.Lock()
	var orphaned []string
	if d.cmd == cmd {
		for id := range d.active {
			orphaned = append(orphaned, id)
		}
		d.active = make(map[string]bool)
		d.running = false
		d.pid = 0
		d.cmd = nil
		d.stdin = nil
	}
	cb := d.onExit
	d.mu.Unlock()

	if cb != nil {
		for _, id := range orphaned {
			cb(id, "swarm daemon exited")
		}
	}
}

func (d *SwarmDaemon) StartAccount(acc model.Account, cfg model.AppSettings, ipcPort int, autoEnabled bool) (uint32, error) {
	d.mu.Lock()
	if err := d.ensureStartedLocked(cfg.GameExePath); err != nil {
		d.mu.Unlock()
		return 0, err
	}
	ready := d.readyCh
	d.mu.Unlock()

	select {
	case <-ready:
	case <-time.After(4 * time.Second):
	}

	sv := model.FindServer(acc.ServerID)
	effPower := acc.TargetPower
	if effPower <= 0 {
		effPower = cfg.TargetPower
	}
	effMap := acc.ResolveTargetMap(cfg.TargetMap)
	proxyURI := ""
	if acc.UseProxy {
		proxyURI = FormatProxyURI(acc.Proxy)
	}

	profile := map[string]any{
		"role":                model.NormalizeRole(acc.Role),
		"auto_enabled":        autoEnabled,
		"target_map":          effMap,
		"target_zone":         cfg.TargetZone,
		"auto_mob_spot":       cfg.AutoMobSpot,
		"kep_x":               cfg.KepX,
		"kep_y":               cfg.KepY,
		"kep_anti_afk":        cfg.KepAntiAfkMode,
		"kep_auto_bean":       cfg.KepAutoEatBean,
		"kep_ask_bean":        cfg.KepAutoAskClanBean,
		"kep_use_yardat":      cfg.KepUseYardat,
		"kep_use_invisible":   cfg.KepUseInvisible,
		"kep_fast_future":     cfg.KepFastFuture,
		"victim_mode":         cfg.VictimMode,
		"revive_target":       cfg.ReviveTarget,
		"target_power":        effPower,
		"victim_x":            cfg.VictimX,
		"victim_y":            cfg.VictimY,
		"victim_hug_mob":      cfg.VictimHugMobIfIdle,
		"victim_use_yardat":   cfg.VictimUseYardat,
		"victim_pick_gold":    cfg.VictimAutoPickGold,
		"victim_fallback_sec": cfg.VictimFallbackHomeSec,
		"use_capsule":         cfg.UseCapsule,
		"fast_future":         cfg.FastFutureShip,
		"boss_dodge":          cfg.BossDodgeEnabled,
		"auto_captcha":        cfg.AutoCaptchaEnabled,
		"game_speed":          cfg.GameSpeed,
	}

	req := map[string]any{
		"op":         "start",
		"account_id": acc.ID,
		"username":   acc.Username,
		"password":   acc.Password,
		"host":       sv.Host,
		"port":       sv.Port,
		"proxy":      proxyURI,
		"hub_port":   ipcPort,
		"map_id":     effMap,
		"zone_mode":  "fixed",
		"zone_id":    cfg.TargetZone,
		"profile":    profile,
	}
	b, err := json.Marshal(req)
	if err != nil {
		return 0, err
	}
	b = append(b, '\n')

	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running || d.stdin == nil {
		return 0, fmt.Errorf("swarm daemon chưa sẵn sàng")
	}
	if _, err := d.stdin.Write(b); err != nil {
		return 0, fmt.Errorf("ghi lệnh swarm thất bại: %w", err)
	}
	d.active[acc.ID] = true
	return d.pid, nil
}

func (d *SwarmDaemon) StopAccount(accountID string) {
	req := map[string]string{"op": "stop", "account_id": accountID}
	b, _ := json.Marshal(req)
	b = append(b, '\n')

	d.mu.Lock()
	delete(d.active, accountID)
	stdin := d.stdin
	running := d.running
	d.mu.Unlock()

	if running && stdin != nil {
		_, _ = stdin.Write(b)
	}
}

func (d *SwarmDaemon) Shutdown() {
	d.mu.Lock()
	stdin := d.stdin
	pid := d.pid
	running := d.running
	d.active = make(map[string]bool)
	d.running = false
	d.stdin = nil
	d.cmd = nil
	d.pid = 0
	d.mu.Unlock()

	if running && stdin != nil {
		_, _ = stdin.Write([]byte("{\"op\":\"shutdown\"}\n"))
		_ = stdin.Close()
	}
	if pid > 0 {
		for waited := 0; waited < 600 && IsProcessAlive(pid); waited += 50 {
			time.Sleep(50 * time.Millisecond)
		}
		if IsProcessAlive(pid) {
			KillProcess(pid)
		}
	}
}

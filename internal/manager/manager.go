package manager

import (
	"context"
	"fmt"
	"sync"
	"time"

	"auto-giam-sm/internal/hub"
	"auto-giam-sm/internal/launcher"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/notify"
	"auto-giam-sm/internal/store"
)

type Hooks struct {
	OnStateChanged func()
}

type Manager struct {
	store    *store.Store
	hub      *hub.Hub
	swarm    *launcher.SwarmDaemon
	hooks    Hooks
	telegram *notify.TelegramClient

	mu               sync.RWMutex
	runtimes         map[string]*model.AccountRuntime
	lastPartySig     map[string]string
	reviveCursor     map[string]int
	activeReviver    map[string]reviveTurn
	inMaintenance    bool
	maintUntil       time.Time
	lastMaintProbeAt time.Time
	maintReason      string
	stopCh           chan struct{}
	stopOnce         sync.Once
}

func New(st *store.Store, hooks Hooks) *Manager {
	m := &Manager{
		store:         st,
		hooks:         hooks,
		telegram:      notify.NewTelegramClient(),
		runtimes:      make(map[string]*model.AccountRuntime),
		lastPartySig:  make(map[string]string),
		reviveCursor:  make(map[string]int),
		activeReviver: make(map[string]reviveTurn),
		stopCh:        make(chan struct{}),
	}
	for _, a := range st.ListAccounts() {
		rt := model.NewDefaultRuntime(a.ID)
		m.runtimes[a.ID] = &rt
	}
	m.swarm = launcher.NewSwarmDaemon(m.onSwarmAccountExit)
	m.hub = hub.New(hub.Callbacks{
		FindPassword:   st.FindPassword,
		OnHello:        m.onHello,
		OnTelemetry:    m.onTelemetry,
		OnLog:          m.onClientLog,
		OnDisconnect:   m.onDisconnect,
		OnCaptchaSolve: m.onCaptchaSolve,
		OnServerMaint:  m.onServerMaint,
	})
	return m
}

func (m *Manager) Telegram() *notify.TelegramClient { return m.telegram }

func (m *Manager) Start(tcpPortOverride int) (int, error) {
	port := tcpPortOverride
	if port < 0 {
		port = m.store.GetSettings().IpcPort
	}
	bound, err := m.hub.Start(port)
	if err != nil {
		return 0, err
	}
	m.store.AppendLog("IPC", "INFO", fmt.Sprintf("Đang lắng nghe trên 127.0.0.1:%d", bound))
	go m.watchdogLoop()
	return bound, nil
}

func (m *Manager) Stop() {
	m.stopOnce.Do(func() {
		close(m.stopCh)
		if m.swarm != nil {
			m.swarm.Shutdown()
		}
		m.hub.Stop()
	})
}

func (m *Manager) isSwarmPID(pid uint32) bool {
	if pid == 0 || m.swarm == nil {
		return false
	}
	spid := m.swarm.PID()
	return spid > 0 && pid == spid
}

func (m *Manager) onSwarmAccountExit(accountID, reason string) {
	acc, ok := m.store.FindAccount(accountID)
	if !ok {
		return
	}
	cfg := m.store.GetSettings()
	now := time.Now()
	m.mu.Lock()
	rt := m.ensureRuntimeLocked(accountID)
	// Bỏ qua callback thoát trễ từ Rust swarm nếu tài khoản đã chuyển sang chế độ Hiện tab (.NET 10).
	if rt.RunMode != "headless" && !m.isSwarmPID(rt.PID) {
		m.mu.Unlock()
		return
	}
	rt.PID = 0
	rt.HWND = 0
	rt.InGame = false
	rt.Connected = false
	rt.IsDead = false
	rt.HealReady = false
	rt.RAMMB = 0
	rt.DisconnectedAt = time.Time{}
	if cfg.AutoRestartOnCrash && rt.UserRequestedRun && !m.inMaintenance &&
		rt.StatusCode != "TARGET_REACHED" && rt.StatusCode != "FATAL_AUTH" && rt.StatusCode != "CAPTCHA_PAUSED" {
		rt.NextAutoRestartAt = now.Add(10 * time.Second)
		rt.StatusCode = "AUTO_RESTART"
		rt.Status = model.TranslateStatus("AUTO_RESTART", "")
	} else if rt.StatusCode != "TARGET_REACHED" && rt.StatusCode != "MAINTENANCE_WAIT" {
		rt.StatusCode = "STOPPED"
		rt.Status = "Đã dừng"
	}
	m.mu.Unlock()
	m.BroadcastPartyForServer(acc.ServerID, true)
	m.emit()
}

func (m *Manager) TCPPort() int { return m.hub.Port() }

func (m *Manager) ensureRuntimeLocked(id string) *model.AccountRuntime {
	rt, ok := m.runtimes[id]
	if !ok {
		v := model.NewDefaultRuntime(id)
		rt = &v
		m.runtimes[id] = rt
	}
	return rt
}

func (m *Manager) SnapshotRuntimes() map[string]model.AccountRuntime {
	m.mu.RLock()
	defer m.mu.RUnlock()
	out := make(map[string]model.AccountRuntime, len(m.runtimes))
	for k, v := range m.runtimes {
		out[k] = *v
	}
	return out
}

func (m *Manager) StartAccounts(ids []string) (int, int) {
	return m.StartAccountsWithMode(ids, "")
}

func (m *Manager) StartAccountsWithMode(ids []string, mode string) (int, int) {
	m.mu.Lock()
	m.inMaintenance = false
	m.maintReason = ""
	m.mu.Unlock()

	targets := m.resolveTargets(ids)
	cfg := m.store.GetSettings()
	started, failed := 0, 0
	for i, acc := range targets {
		if m.startSingle(acc, cfg, mode) {
			started++
		} else {
			failed++
		}
		m.emit()
		if i+1 < len(targets) {
			stagger := cfg.LaunchStaggerMs
			if mode == "headless" && stagger > 150 {
				stagger = 150
			}
			if stagger > 0 {
				time.Sleep(time.Duration(stagger) * time.Millisecond)
			}
		}
	}
	return started, failed
}

func (m *Manager) isAccountRunningLocked(accID string, rt *model.AccountRuntime) bool {
	if rt == nil {
		return false
	}
	if rt.RunMode == "headless" || m.isSwarmPID(rt.PID) {
		return m.swarm != nil && m.swarm.IsAccountActive(accID)
	}
	return rt.PID > 0 && launcher.IsProcessAlive(rt.PID)
}

func (m *Manager) countAliveTabsLocked() int {
	n := 0
	for id, rt := range m.runtimes {
		if m.isAccountRunningLocked(id, rt) {
			n++
		}
	}
	return n
}

func (m *Manager) startSingle(acc model.Account, cfg model.AppSettings, mode string) bool {
	m.mu.Lock()
	rt := m.ensureRuntimeLocked(acc.ID)
	if m.isAccountRunningLocked(acc.ID, rt) {
		wantSwitch := mode != "" && rt.RunMode != "" && rt.RunMode != mode
		m.mu.Unlock()
		if !wantSwitch {
			return true
		}
		m.StopAccounts([]string{acc.ID})
		time.Sleep(3000 * time.Millisecond)
		m.mu.Lock()
		rt = m.ensureRuntimeLocked(acc.ID)
		if m.isAccountRunningLocked(acc.ID, rt) {
			m.mu.Unlock()
			return true
		}
	}
	if cfg.MaxTabs > 0 && m.countAliveTabsLocked() >= cfg.MaxTabs {
		m.mu.Unlock()
		m.store.AppendLog(acc.Username, "WARN", fmt.Sprintf("Đạt giới hạn Max Tabs (%d) — bỏ qua mở thêm tab.", cfg.MaxTabs))
		return false
	}
	effMode := mode
	if effMode == "" {
		if rt.RunMode != "" {
			effMode = rt.RunMode
		} else if cfg.HeadlessMode {
			effMode = "headless"
		} else {
			effMode = "visible"
		}
	}
	autoOn := rt.AutoEnabled
	hideOnReady := false
	m.mu.Unlock()

	roleTag := "Giảm SM"
	if acc.IsKep() {
		roleTag = "Acc Kẹp"
	}

	if effMode == "headless" && m.swarm != nil && launcher.IsSwarmAvailable(cfg.GameExePath) {
		pid, err := m.swarm.StartAccount(acc, cfg, m.hub.Port(), autoOn)
		if err != nil {
			m.store.AppendLog(acc.Username, "ERROR", err.Error())
			return false
		}
		m.mu.Lock()
		rt = m.ensureRuntimeLocked(acc.ID)
		rt.PID = pid
		rt.RunMode = "headless"
		rt.HWND = 0
		rt.WindowVisible = false
		rt.UserRequestedRun = true
		rt.NextAutoRestartAt = time.Time{}
		rt.DisconnectedAt = time.Now()
		rt.StatusCode = "STARTING"
		rt.Status = model.TranslateStatus("STARTING", "")
		m.mu.Unlock()
		m.store.AppendLog(acc.Username, "INFO", fmt.Sprintf("Đã chạy ẩn Rust Swarm (PID %d) [%s]", pid, roleTag))
		return true
	}

	pid, err := launcher.StartGame(context.Background(), acc, cfg, m.hub.Port(), autoOn, hideOnReady, func(p uint32, hwnd uintptr) {
		m.mu.Lock()
		if r := m.runtimes[acc.ID]; r != nil && r.PID == p {
			r.HWND = hwnd
			r.WindowVisible = launcher.IsWindowVisible(hwnd)
		}
		m.mu.Unlock()
		if m.store.GetSettings().AutoTileOnStart && !hideOnReady {
			m.TileWindows()
		}
		m.emit()
	})
	if err != nil {
		m.store.AppendLog(acc.Username, "ERROR", err.Error())
		return false
	}

	m.mu.Lock()
	rt = m.ensureRuntimeLocked(acc.ID)
	rt.PID = pid
	rt.RunMode = "visible"
	rt.WindowVisible = true
	rt.UserRequestedRun = true
	rt.NextAutoRestartAt = time.Time{}
	rt.DisconnectedAt = time.Now()
	rt.StatusCode = "STARTING"
	rt.Status = model.TranslateStatus("STARTING", "")
	m.mu.Unlock()

	m.store.AppendLog(acc.Username, "INFO", fmt.Sprintf("Đã mở game .NET 10 (PID %d) [%s]", pid, roleTag))
	return true
}

func (m *Manager) StopAccounts(ids []string) int {
	targets := m.resolveTargets(ids)
	for _, acc := range targets {
		m.mu.Lock()
		rt := m.ensureRuntimeLocked(acc.ID)
		pid := rt.PID
		isSwarm := rt.RunMode == "headless" || m.isSwarmPID(pid)
		rt.UserRequestedRun = false
		rt.NextAutoRestartAt = time.Time{}
		m.mu.Unlock()

		if m.hub.IsConnected(acc.ID) {
			m.hub.SendQuit(acc.ID)
		}
		if isSwarm || (m.swarm != nil && m.swarm.IsAccountActive(acc.ID)) {
			if m.swarm != nil {
				m.swarm.StopAccount(acc.ID)
			}
		} else if pid > 0 {
			deadline := time.Now().Add(1200 * time.Millisecond)
			for time.Now().Before(deadline) && launcher.IsProcessAlive(pid) {
				time.Sleep(60 * time.Millisecond)
			}
			if launcher.IsProcessAlive(pid) {
				launcher.KillProcess(pid)
			}
		}

		m.mu.Lock()
		rt = m.ensureRuntimeLocked(acc.ID)
		rt.PID = 0
		rt.HWND = 0
		rt.RAMMB = 0
		rt.InGame = false
		rt.Connected = false
		rt.StatusCode = "STOPPED"
		rt.Status = "Đã dừng"
		m.mu.Unlock()
		m.ClearPendingCaptcha(acc.ID)
		m.BroadcastPartyForServer(acc.ServerID, true)
	}
	m.emit()
	return len(targets)
}

func (m *Manager) ResetAccounts(ids []string) {
	m.StopAccounts(ids)
	time.Sleep(300 * time.Millisecond)
	m.StartAccounts(ids)
}

func (m *Manager) SetAuto(ids []string, enabled bool) {
	targets := m.resolveTargets(ids)
	for _, acc := range targets {
		m.mu.Lock()
		rt := m.ensureRuntimeLocked(acc.ID)
		rt.AutoEnabled = enabled
		m.mu.Unlock()
		if m.hub.IsConnected(acc.ID) {
			m.hub.SendSetAuto(acc.ID, enabled)
		}
	}
	m.emit()
}

func (m *Manager) ResetStats(ids []string) {
	targets := m.resolveTargets(ids)
	for _, acc := range targets {
		m.mu.Lock()
		rt := m.ensureRuntimeLocked(acc.ID)
		rt.ReducedPower = 0
		rt.LastDrop = 0
		rt.DeathCount = 0
		rt.DropPerMin = 0
		m.mu.Unlock()
		if m.hub.IsConnected(acc.ID) {
			m.hub.SendResetStats(acc.ID)
		}
	}
	m.emit()
}

func (m *Manager) SyncAllConfigs() {
	cfg := m.store.GetSettings()
	for _, acc := range m.store.ListAccounts() {
		if m.hub.IsConnected(acc.ID) {
			m.hub.SendUpdateConfig(acc.ID, cfg, acc)
		}
	}
	m.BroadcastAllServers(true)
}

func (m *Manager) SyncAccountConfig(acc model.Account, oldServerID string) {
	cfg := m.store.GetSettings()
	if m.hub.IsConnected(acc.ID) {
		m.hub.SendUpdateConfig(acc.ID, cfg, acc)
	}
	if oldServerID != "" && oldServerID != acc.ServerID {
		m.BroadcastPartyForServer(oldServerID, true)
	}
	m.BroadcastPartyForServer(acc.ServerID, true)
	m.emit()
}

func (m *Manager) OnAccountsDeleted(ids []string) {
	m.StopAccounts(ids)
	m.mu.Lock()
	for _, id := range ids {
		delete(m.runtimes, id)
		delete(m.lastPartySig, id)
	}
	m.mu.Unlock()
	m.BroadcastAllServers(true)
	m.emit()
}

func (m *Manager) onHello(accountID string, pid uint32) {
	acc, ok := m.store.FindAccount(accountID)
	if !ok {
		return
	}
	cfg := m.store.GetSettings()
	m.mu.Lock()
	rt := m.ensureRuntimeLocked(accountID)
	if pid > 0 {
		rt.PID = pid
	}
	rt.Connected = true
	rt.DisconnectedAt = time.Time{}
	rt.StatusCode = "CONNECTING"
	rt.Status = model.TranslateStatus("CONNECTING", "")
	rt.LastSeenUnixMs = time.Now().UnixMilli()
	autoOn := rt.AutoEnabled
	delete(m.lastPartySig, accountID)
	m.mu.Unlock()

	m.store.AppendLog(acc.Username, "NET", fmt.Sprintf("Kết nối IPC thành công (PID %d)", pid))
	m.hub.SendUpdateConfig(accountID, cfg, acc)
	m.hub.SendSetAuto(accountID, autoOn)
	m.BroadcastPartyForServer(acc.ServerID, true)
	m.emit()
}

func (m *Manager) onTelemetry(msg hub.TelemetryMsg) {
	acc, ok := m.store.FindAccount(msg.AccountID)
	if !ok {
		return
	}
	m.mu.Lock()
	rt := m.ensureRuntimeLocked(acc.ID)
	partyChanged := rt.InGame != msg.InGame ||
		rt.MapID != msg.MapID ||
		rt.ZoneID != msg.ZoneID ||
		rt.IsDead != msg.IsDead ||
		rt.PetDead != msg.PetDead ||
		rt.SpotReady != msg.SpotReady ||
		rt.HealReady != msg.HealReady ||
		(msg.CharID > 0 && rt.CharID != msg.CharID) ||
		(!acc.IsKep() && (absInt(rt.PosX-msg.PosX) >= 24 || absInt(rt.PosY-msg.PosY) >= 24))

	if msg.PID > 0 {
		rt.PID = msg.PID
	}
	rt.Connected = true
	rt.DisconnectedAt = time.Time{}
	rt.InGame = msg.InGame
	rt.IsDead = msg.IsDead
	rt.HealReady = msg.HealReady
	rt.HealCdMs = msg.HealCdMs
	rt.AutoEnabled = msg.AutoEnabled
	if msg.CharID > 0 {
		rt.CharID = msg.CharID
	}
	if msg.CharName != "" {
		rt.CharName = msg.CharName
	}
	if msg.PosX > 0 || msg.PosY > 0 {
		rt.PosX = msg.PosX
		rt.PosY = msg.PosY
	}
	rt.MapID = msg.MapID
	rt.MapName = msg.MapName
	rt.ZoneID = msg.ZoneID
	rt.OtherPlayers = msg.OtherPlayers
	rt.CFlag = msg.CFlag
	rt.HP, rt.HPMax = msg.HP, msg.HPMax
	rt.MP, rt.MPMax = msg.MP, msg.MPMax
	rt.Damage = msg.Damage
	rt.Defense = msg.Defense
	rt.Crit = msg.Crit
	rt.Potential = msg.Potential
	rt.HasYardat = msg.HasYardat
	rt.WearingYardat = msg.WearingYardat
	rt.WearingInvisible = msg.WearingInvisible
	rt.SpotReady = msg.SpotReady
	rt.PetDead = msg.PetDead
	if msg.PetHP >= 0 {
		rt.PetHP = msg.PetHP
	}
	if msg.PetPower > 0 {
		rt.PetPower = msg.PetPower
	}
	if msg.GameSpeed > 0 {
		rt.GameSpeed = msg.GameSpeed
	}
	if msg.CurrentPower > 0 {
		rt.CurrentPower = msg.CurrentPower
	}
	if msg.InitialPower > 0 {
		rt.InitialPower = msg.InitialPower
	}
	if msg.ReducedPower >= 0 {
		rt.ReducedPower = msg.ReducedPower
	}
	if msg.LastDrop >= 0 {
		rt.LastDrop = msg.LastDrop
	}
	if msg.DeathCount >= 0 {
		rt.DeathCount = msg.DeathCount
	}
	if msg.DropPerMin >= 0 {
		rt.DropPerMin = msg.DropPerMin
	}
	prevCode := rt.StatusCode
	rt.StatusCode = msg.StatusCode
	rt.Status = model.TranslateStatus(msg.StatusCode, msg.Status)
	if msg.StatusCode == "TARGET_REACHED" || msg.StatusCode == "FATAL_AUTH" || msg.StatusCode == "CAPTCHA_PAUSED" {
		rt.UserRequestedRun = false
	}
	rt.LastSeenUnixMs = time.Now().UnixMilli()
	curPower := rt.CurrentPower
	m.mu.Unlock()

	if prevCode != msg.StatusCode {
		cfg := m.store.GetSettings()
		if cfg.TelegramEnabled {
			svName := model.FindServer(acc.ServerID).Name
			switch msg.StatusCode {
			case "TARGET_REACHED":
				go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "reached_"+acc.ID, 15*time.Minute,
					notify.FormatAlert(svName, "Đã đạt mốc SM mục tiêu", fmt.Sprintf("Tài khoản %s dừng ở SM %d.", acc.Username, curPower)))
			case "FATAL_AUTH":
				go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "auth_"+acc.ID, 30*time.Minute,
					notify.FormatAlert(svName, "Lỗi đăng nhập tài khoản", fmt.Sprintf("Tài khoản %s: %s", acc.Username, msg.Status)))
			case "CAPTCHA_PAUSED":
				go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "cap_pause_"+acc.ID, 10*time.Minute,
					notify.FormatAlert(svName, "Tạm dừng do CAPTCHA", fmt.Sprintf("Tài khoản %s cần kiểm tra Captcha.", acc.Username)))
			}
		}
	}

	if partyChanged {
		m.BroadcastPartyForServer(acc.ServerID, false)
	}
	m.emit()
}

func (m *Manager) onClientLog(source, level, message string) {
	m.store.AppendLog(source, level, message)
	m.emit()
}

func (m *Manager) onDisconnect(accountID, reason string) {
	acc, ok := m.store.FindAccount(accountID)
	if !ok {
		return
	}
	m.mu.Lock()
	rt := m.ensureRuntimeLocked(accountID)
	rt.Connected = false
	rt.InGame = false
	rt.IsDead = false
	rt.HealReady = false
	if rt.PID > 0 && launcher.IsProcessAlive(rt.PID) {
		if rt.DisconnectedAt.IsZero() {
			rt.DisconnectedAt = time.Now()
		}
		rt.StatusCode = "DISCONNECTED"
		rt.Status = "Mất kết nối, đang thử lại..."
	} else {
		rt.PID = 0
		rt.DisconnectedAt = time.Time{}
		rt.StatusCode = "STOPPED"
		rt.Status = "Đã dừng"
	}
	delete(m.lastPartySig, accountID)
	m.mu.Unlock()
	m.ClearPendingCaptcha(accountID)
	m.store.AppendLog(acc.Username, "WARN", "Ngắt kết nối IPC ("+reason+")")
	m.BroadcastPartyForServer(acc.ServerID, true)
	m.emit()
}

func (m *Manager) resolveTargets(ids []string) []model.Account {
	all := m.store.ListAccounts()
	if len(ids) == 0 {
		return all
	}
	want := make(map[string]bool, len(ids))
	for _, id := range ids {
		want[id] = true
	}
	var out []model.Account
	for _, a := range all {
		if want[a.ID] {
			out = append(out, a)
		}
	}
	return out
}

func (m *Manager) emit() {
	if m.hooks.OnStateChanged != nil {
		m.hooks.OnStateChanged()
	}
}

func absInt(x int) int {
	if x < 0 {
		return -x
	}
	return x
}

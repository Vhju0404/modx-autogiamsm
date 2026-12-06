package manager

import (
	"context"
	"fmt"
	"io"
	"net"
	"strings"
	"sync"
	"time"

	"auto-giam-sm/internal/launcher"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/notify"
	"auto-giam-sm/internal/proxy"
)

// onServerMaint xử lý thông báo bảo trì từ client: đóng toàn bộ tab cho VPS nghỉ,
// giữ nguyên UserRequestedRun để tự mở lại sau khi dò bắt tay NRO (cmd -27) thành công mỗi 60s.
func (m *Manager) onServerMaint(accountID, username, rawMsg string) {
	cfg := m.store.GetSettings()
	if !cfg.AutoMaintenance {
		return
	}
	clean := strings.TrimSpace(rawMsg)
	isImminent := strings.HasPrefix(clean, "imminent|")
	dispMsg := strings.TrimPrefix(clean, "imminent|")

	waitBeforeProbe := 60 * time.Second
	reason := "Server đang bảo trì — tự dò bắt tay NRO mỗi 60s"
	if isImminent {
		waitBeforeProbe = 2 * time.Minute
		reason = "Server sắp bảo trì (≤ 1p) — tạm đóng tab, dò mở lại sau 2p"
	}

	m.mu.Lock()
	already := m.inMaintenance
	m.inMaintenance = true
	m.maintUntil = time.Now().Add(waitBeforeProbe)
	m.lastMaintProbeAt = time.Time{}
	m.maintReason = reason
	m.mu.Unlock()

	if cfg.TelegramEnabled {
		go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "maint_global", 10*time.Minute,
			notify.FormatAlert("NRO", "Server bảo trì — tạm nghỉ VPS", dispMsg))
	}

	if !already {
		m.store.AppendLog("MAINT", "WARN", fmt.Sprintf("%s báo bảo trì (%s) → đóng toàn bộ tab nghỉ VPS, tự dò NRO mỗi 60s.", username, dispMsg))
		go m.stopAllTabsForMaintenance(reason)
		m.emit()
	}
}

func (m *Manager) stopAllTabsForMaintenance(reason string) {
	accs := m.store.ListAccounts()
	var wg sync.WaitGroup
	sem := make(chan struct{}, 16)
	for _, acc := range accs {
		m.mu.RLock()
		rt := m.runtimes[acc.ID]
		pid := uint32(0)
		if rt != nil {
			pid = rt.PID
		}
		m.mu.RUnlock()
		if pid == 0 {
			continue
		}
		a := acc
		p := pid
		wg.Add(1)
		go func() {
			defer wg.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			if m.hub.IsConnected(a.ID) {
				m.hub.SendQuit(a.ID)
			}
			if m.isSwarmPID(p) || (m.swarm != nil && m.swarm.IsAccountActive(a.ID)) {
				if m.swarm != nil {
					m.swarm.StopAccount(a.ID)
				}
			} else {
				deadline := time.Now().Add(1200 * time.Millisecond)
				for time.Now().Before(deadline) && launcher.IsProcessAlive(p) {
					time.Sleep(60 * time.Millisecond)
				}
				if launcher.IsProcessAlive(p) {
					launcher.KillProcess(p)
				}
			}
			m.mu.Lock()
			r := m.ensureRuntimeLocked(a.ID)
			r.PID = 0
			r.HWND = 0
			r.InGame = false
			r.Connected = false
			r.IsDead = false
			r.HealReady = false
			r.RAMMB = 0
			r.DisconnectedAt = time.Time{}
			r.StatusCode = "MAINTENANCE_WAIT"
			r.Status = reason
			m.mu.Unlock()
		}()
	}
	wg.Wait()
	m.emit()
}

// GetMaintenanceStatus trả trạng thái bảo trì hiện tại cho UI.
func (m *Manager) GetMaintenanceStatus() (bool, string) {
	m.mu.RLock()
	defer m.mu.RUnlock()
	return m.inMaintenance, m.maintReason
}

// tickMaintenanceProbe trả true nếu hệ thống đang tạm nghỉ bảo trì.
func (m *Manager) tickMaintenanceProbe(now time.Time) bool {
	m.mu.RLock()
	active := m.inMaintenance
	until := m.maintUntil
	lastProbe := m.lastMaintProbeAt
	m.mu.RUnlock()
	if !active {
		return false
	}
	if !until.IsZero() && now.Before(until) {
		return true
	}
	if !lastProbe.IsZero() && now.Sub(lastProbe) < 60*time.Second {
		return true
	}

	m.mu.Lock()
	m.lastMaintProbeAt = now
	m.mu.Unlock()

	if !m.probeAnyServerPort() {
		m.mu.Lock()
		m.maintReason = "Server NRO chưa mở (đã dò bắt tay) — thử lại sau 60s"
		m.mu.Unlock()
		m.store.AppendLog("MAINT", "WARN", "Dò bắt tay server NRO chưa mở → chờ tiếp 60s...")
		m.emit()
		return true
	}

	m.mu.Lock()
	m.inMaintenance = false
	m.maintUntil = time.Time{}
	m.maintReason = ""
	delayIdx := 0
	for _, acc := range m.store.ListAccounts() {
		if rt := m.runtimes[acc.ID]; rt != nil && rt.UserRequestedRun && rt.PID == 0 {
			rt.NextAutoRestartAt = now.Add(time.Duration(delayIdx) * 1500 * time.Millisecond)
			rt.StatusCode = "AUTO_RESTART"
			rt.Status = "Server đã mở — chuẩn bị vào lại..."
			delayIdx++
		}
	}
	m.mu.Unlock()

	m.store.AppendLog("MAINT", "INFO", "Server NRO đã mở lại & bắt tay thành công → tự động mở lại dàn acc!")
	cfg := m.store.GetSettings()
	if cfg.TelegramEnabled {
		go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "maint_open", 5*time.Minute,
			notify.FormatAlert("NRO", "Server đã mở lại", "Bắt tay cmd -27 thành công — đang tự động mở lại dàn acc."))
	}
	m.emit()
	return false
}

func (m *Manager) probeAnyServerPort() bool {
	type target struct {
		host, rawProxy string
		port           int
	}
	seen := make(map[string]bool)
	targets := make([]target, 0, 8)

	for _, acc := range m.store.ListAccounts() {
		sv := model.FindServer(acc.ServerID)
		if strings.TrimSpace(sv.Host) == "" {
			continue
		}
		port := sv.Port
		if port <= 0 {
			port = 14445
		}
		if acc.UseProxy && strings.TrimSpace(acc.Proxy) != "" && len(targets) < 5 {
			k := fmt.Sprintf("%s:%d@%s", sv.Host, port, acc.Proxy)
			if !seen[k] {
				seen[k] = true
				targets = append(targets, target{host: sv.Host, port: port, rawProxy: acc.Proxy})
			}
		}
		dk := fmt.Sprintf("direct|%s:%d", sv.Host, port)
		if !seen[dk] && len(targets) < 8 {
			seen[dk] = true
			targets = append(targets, target{host: sv.Host, port: port})
		}
	}
	if len(targets) == 0 {
		sv := model.FindServer("sv1")
		targets = append(targets, target{host: sv.Host, port: sv.Port})
	}

	for _, t := range targets {
		if t.rawProxy != "" {
			if p, _, err := proxy.ParseLineDetailed(t.rawProxy, "http"); err == nil {
				ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
				conn, err := proxy.DialTarget(ctx, p, t.host, t.port, 5*time.Second)
				cancel()
				if err == nil {
					ok := ProbeNROHandshakeOnConn(conn, 4*time.Second)
					_ = conn.Close()
					if ok {
						return true
					}
				}
			}
		} else {
			if ProbeNROHandshake(fmt.Sprintf("%s:%d", t.host, t.port), 4*time.Second) {
				return true
			}
		}
	}
	return false
}

// ProbeNROHandshake kiểm tra TCP + bắt tay giao thức NRO (cmd -27 = 0xE5 xin session key).
func ProbeNROHandshake(addr string, timeout time.Duration) bool {
	conn, err := net.DialTimeout("tcp", addr, timeout)
	if err != nil {
		return false
	}
	defer conn.Close()
	return ProbeNROHandshakeOnConn(conn, timeout)
}

// ProbeNROHandshakeOnConn thực thi trao đổi gói cmd -27 trên 1 kết nối TCP/Tunnel.
func ProbeNROHandshakeOnConn(conn net.Conn, timeout time.Duration) bool {
	_ = conn.SetDeadline(time.Now().Add(timeout))
	if _, err := conn.Write([]byte{0xE5, 0x00, 0x00}); err != nil {
		return false
	}
	var hdr [3]byte
	if _, err := io.ReadFull(conn, hdr[:]); err != nil {
		return false
	}
	if hdr[0] != 0xE5 {
		return false
	}
	bodyLen := int(hdr[1])<<8 | int(hdr[2])
	if bodyLen < 2 || bodyLen > 4096 {
		return false
	}
	body := make([]byte, bodyLen)
	if _, err := io.ReadFull(conn, body); err != nil {
		return false
	}
	keyLen := int(body[0])
	return keyLen >= 1 && keyLen <= bodyLen-1
}

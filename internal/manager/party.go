package manager

import (
	"encoding/json"
	"sort"
	"strings"
	"time"

	"auto-giam-sm/internal/hub"
	"auto-giam-sm/internal/launcher"
	"auto-giam-sm/internal/model"
)

const reviveTurnTimeout = 2500 * time.Millisecond

type reviveTurn struct {
	AssigneeID string
	AssignedAt time.Time
}

func (m *Manager) BroadcastAllServers(force bool) {
	seen := map[string]bool{}
	for _, a := range m.store.ListAccounts() {
		if !seen[a.ServerID] {
			seen[a.ServerID] = true
			m.BroadcastPartyForServer(a.ServerID, force)
		}
	}
}

func (m *Manager) BroadcastPartyForServer(serverID string, force bool) {
	if serverID == "" {
		return
	}
	accs := m.store.ListAccounts()
	cfg := m.store.GetSettings()

	m.mu.Lock()
	payload := m.buildPartyPayloadLocked(accs, cfg, serverID, time.Now())
	m.mu.Unlock()

	sigBytes, _ := json.Marshal(payload)
	sig := string(sigBytes)

	for _, acc := range accs {
		if !strings.EqualFold(acc.ServerID, serverID) || !m.hub.IsConnected(acc.ID) {
			continue
		}
		m.mu.Lock()
		prev := m.lastPartySig[acc.ID]
		if !force && prev == sig {
			m.mu.Unlock()
			continue
		}
		m.lastPartySig[acc.ID] = sig
		m.mu.Unlock()
		m.hub.SendSyncParty(acc.ID, payload)
	}
}

// BuildPartyPayload builds a snapshot of party state + round-robin revive assignment (used by tests & scheduler).
func (m *Manager) buildPartyPayloadLocked(accounts []model.Account, cfg model.AppSettings, serverID string, now time.Time) hub.PartySyncPayload {
	var same []model.Account
	for _, a := range accounts {
		if strings.EqualFold(a.ServerID, serverID) {
			same = append(same, a)
		}
	}

	p := hub.PartySyncPayload{
		TargetMapID:   cfg.TargetMap,
		TargetZoneID:  cfg.TargetZone,
		AnchorMapID:   -1,
		AnchorZoneID:  -1,
		ReviveTarget:  cfg.ReviveTarget,
		KepCharIDs:    []int{},
		VictimCharIDs: []int{},
		VictimNames:   []string{},
		AllyCharIDs:   []int{},
		AllyNames:     []string{},
	}

	var keps []model.Account
	var activeVictim *model.Account
	var activeVictimRT *model.AccountRuntime
	var anchorKep *model.Account
	var anchorKepRT *model.AccountRuntime
	kepIDSet := map[int]bool{}

	for i := range same {
		a := same[i]
		rt := m.runtimes[a.ID]
		if a.IsKep() {
			keps = append(keps, a)
			if rt != nil && (rt.UserRequestedRun || rt.Connected || rt.InGame) {
				p.HasActiveKep = true
			}
			if rt != nil && rt.InGame && rt.CharID > 0 && rt.MapID == cfg.TargetMap && rt.ZoneID == cfg.TargetZone {
				kepIDSet[rt.CharID] = true
				if rt.AutoEnabled && !rt.IsDead {
					p.ReadyKepCount++
				}
				preferThis := anchorKep == nil || (!anchorKepRT.SpotReady && rt.SpotReady)
				if preferThis {
					cp := a
					anchorKep = &cp
					anchorKepRT = rt
				}
			}
		} else {
			if rt != nil && rt.InGame && rt.MapID == cfg.TargetMap && rt.ZoneID == cfg.TargetZone {
				curNeed := rt.IsDead || (cfg.ReviveTarget != model.ReviveTargetChar && rt.PetDead)
				prevNeed := activeVictimRT != nil && (activeVictimRT.IsDead || (cfg.ReviveTarget != model.ReviveTargetChar && activeVictimRT.PetDead))
				if activeVictim == nil || (curNeed && !prevNeed) {
					cp := a
					activeVictim = &cp
					activeVictimRT = rt
				}
			} else if activeVictim == nil && rt != nil && rt.InGame && rt.CharID > 0 {
				cp := a
				activeVictim = &cp
				activeVictimRT = rt
			}
		}
	}

	if anchorKep != nil && anchorKepRT != nil {
		p.AnchorCharID = anchorKepRT.CharID
		p.AnchorUsername = anchorKep.Username
		p.AnchorCharName = anchorKepRT.CharName
		p.AnchorMapID = anchorKepRT.MapID
		p.AnchorZoneID = anchorKepRT.ZoneID
		p.AnchorReady = anchorKepRT.SpotReady || anchorKepRT.StatusCode == "KEP_STANDBY" || anchorKepRT.StatusCode == "KEP_COOLDOWN"
	}

	victimInZoneDead := false
	victimInZonePetDead := false
	if activeVictim != nil && activeVictimRT != nil {
		p.VictimCharID = activeVictimRT.CharID
		p.VictimUsername = activeVictim.Username
		p.VictimCharName = activeVictimRT.CharName
		p.VictimDead = activeVictimRT.IsDead
		p.VictimPetDead = activeVictimRT.PetDead
		p.VictimX = activeVictimRT.PosX
		p.VictimY = activeVictimRT.PosY
		inTarget := activeVictimRT.MapID == cfg.TargetMap && activeVictimRT.ZoneID == cfg.TargetZone
		victimInZoneDead = inTarget && activeVictimRT.IsDead
		victimInZonePetDead = inTarget && activeVictimRT.PetDead
	}

	needRevive := false
	switch cfg.ReviveTarget {
	case model.ReviveTargetPet:
		needRevive = victimInZonePetDead
	case model.ReviveTargetBoth:
		needRevive = victimInZoneDead || victimInZonePetDead
	default:
		needRevive = victimInZoneDead
	}

	// Round-robin Revive Scheduler: chỉ giao lượt hồi sinh ở chế độ Kẹp Namek hồi sinh tại chỗ!
	key := strings.ToLower(serverID)
	if !needRevive || cfg.VictimMode == model.VictimModeHomeTele {
		delete(m.activeReviver, key)
	} else {
		p.ReviveAssigneeID = m.pickReviverLocked(key, keps, cfg, now)
	}

	vIDSet, aIDSet := map[int]bool{}, map[int]bool{}
	vNameSet, aNameSet := map[string]bool{}, map[string]bool{}
	for _, a := range same {
		rt := m.runtimes[a.ID]
		if rt != nil && rt.CharID > 0 {
			aIDSet[rt.CharID] = true
			if !a.IsKep() {
				vIDSet[rt.CharID] = true
			}
		}
		if a.Username != "" {
			aNameSet[a.Username] = true
			if !a.IsKep() {
				vNameSet[a.Username] = true
			}
		}
		if rt != nil && rt.CharName != "" {
			aNameSet[rt.CharName] = true
			if !a.IsKep() {
				vNameSet[rt.CharName] = true
			}
		}
	}
	for id := range kepIDSet {
		p.KepCharIDs = append(p.KepCharIDs, id)
	}
	for id := range vIDSet {
		p.VictimCharIDs = append(p.VictimCharIDs, id)
	}
	for id := range aIDSet {
		p.AllyCharIDs = append(p.AllyCharIDs, id)
	}
	for n := range vNameSet {
		p.VictimNames = append(p.VictimNames, n)
	}
	for n := range aNameSet {
		p.AllyNames = append(p.AllyNames, n)
	}
	sort.Ints(p.KepCharIDs)
	sort.Ints(p.VictimCharIDs)
	sort.Ints(p.AllyCharIDs)
	sort.Strings(p.VictimNames)
	sort.Strings(p.AllyNames)
	return p
}

func (m *Manager) isKepReadyLocked(accID string, cfg model.AppSettings) bool {
	rt := m.runtimes[accID]
	if rt == nil || !rt.InGame || !rt.AutoEnabled || rt.IsDead {
		return false
	}
	return rt.MapID == cfg.TargetMap && rt.ZoneID == cfg.TargetZone && rt.HealReady
}

func (m *Manager) pickReviverLocked(serverKey string, keps []model.Account, cfg model.AppSettings, now time.Time) string {
	if len(keps) == 0 {
		delete(m.activeReviver, serverKey)
		return ""
	}
	if cur, ok := m.activeReviver[serverKey]; ok && cur.AssigneeID != "" {
		if now.Sub(cur.AssignedAt) < reviveTurnTimeout && m.isKepReadyLocked(cur.AssigneeID, cfg) {
			return cur.AssigneeID
		}
	}
	start := m.reviveCursor[serverKey] % len(keps)
	for offset := 0; offset < len(keps); offset++ {
		idx := (start + offset) % len(keps)
		cand := keps[idx]
		if m.isKepReadyLocked(cand.ID, cfg) {
			m.activeReviver[serverKey] = reviveTurn{AssigneeID: cand.ID, AssignedAt: now}
			m.reviveCursor[serverKey] = (idx + 1) % len(keps)
			return cand.ID
		}
	}
	delete(m.activeReviver, serverKey)
	return ""
}

func (m *Manager) EvaluateParty(serverID string, now time.Time) hub.PartySyncPayload {
	accs := m.store.ListAccounts()
	cfg := m.store.GetSettings()
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.buildPartyPayloadLocked(accs, cfg, serverID, now)
}

func (m *Manager) InjectRuntimeForTest(rt model.AccountRuntime) {
	m.mu.Lock()
	cp := rt
	m.runtimes[rt.AccountID] = &cp
	m.mu.Unlock()
}

func (m *Manager) CaptureCoords(role string, accountID string) (mapID, zoneID, x, y int, source string, ok bool) {
	wantRole := model.NormalizeRole(role)
	accs := m.store.ListAccounts()
	m.mu.RLock()
	defer m.mu.RUnlock()

	if accountID != "" {
		for _, a := range accs {
			if a.ID == accountID {
				if rt := m.runtimes[a.ID]; rt != nil && rt.InGame && rt.PosX > 0 {
					return rt.MapID, rt.ZoneID, rt.PosX, rt.PosY, a.Username, true
				}
			}
		}
	}
	for _, a := range accs {
		if model.NormalizeRole(a.Role) != wantRole {
			continue
		}
		if rt := m.runtimes[a.ID]; rt != nil && rt.InGame && rt.PosX > 0 {
			return rt.MapID, rt.ZoneID, rt.PosX, rt.PosY, a.Username, true
		}
	}
	return -1, -1, 0, 0, "", false
}

func (m *Manager) hasAnyDeadVictimLocked() bool {
	reviveTarget := m.store.GetSettings().ReviveTarget
	for _, a := range m.store.ListAccounts() {
		if a.IsKep() {
			continue
		}
		if rt := m.runtimes[a.ID]; rt != nil && rt.InGame {
			if rt.IsDead || (reviveTarget != model.ReviveTargetChar && rt.PetDead) {
				return true
			}
		}
	}
	return false
}

func (m *Manager) watchdogLoop() {
	tick := time.NewTicker(1 * time.Second)
	defer tick.Stop()
	n := 0
	for {
		select {
		case <-m.stopCh:
			return
		case <-tick.C:
			n++
			m.hub.SweepStale(18 * time.Second)
			cfg := m.store.GetSettings()
			now := time.Now()
			if m.tickMaintenanceProbe(now) {
				continue
			}
			changed := false
			type restartItem struct {
				acc  model.Account
				mode string
			}
			var toRestart []restartItem
			swarmTotalMB := 0
			swarmActive := 0
			if n%5 == 0 && m.swarm != nil {
				if spid := m.swarm.PID(); spid > 0 {
					swarmTotalMB = launcher.GetProcessMemoryMB(spid)
					swarmActive = m.swarm.ActiveCount()
				}
			}

			for _, acc := range m.store.ListAccounts() {
				m.mu.Lock()
				rt := m.ensureRuntimeLocked(acc.ID)
				isSwarm := rt.RunMode == "headless" || m.isSwarmPID(rt.PID)
				if rt.PID > 0 {
					alive := launcher.IsProcessAlive(rt.PID)
					if isSwarm {
						alive = alive && m.swarm != nil && m.swarm.IsAccountActive(acc.ID)
					}
					if !alive {
						rt.PID = 0
						rt.HWND = 0
						rt.InGame = false
						rt.Connected = false
						rt.IsDead = false
						rt.HealReady = false
						rt.RAMMB = 0
						rt.DisconnectedAt = time.Time{}
						if cfg.AutoRestartOnCrash && rt.UserRequestedRun &&
							rt.StatusCode != "TARGET_REACHED" && rt.StatusCode != "FATAL_AUTH" && rt.StatusCode != "CAPTCHA_PAUSED" {
							rt.NextAutoRestartAt = now.Add(10 * time.Second)
							rt.StatusCode = "AUTO_RESTART"
							rt.Status = model.TranslateStatus("AUTO_RESTART", "")
							m.store.AppendLog(acc.Username, "WARN", "Phiên game thoát bất thường — tự mở lại sau 10s.")
						} else if rt.StatusCode != "TARGET_REACHED" {
							rt.StatusCode = "STOPPED"
							rt.Status = "Đã dừng"
						}
						changed = true
					} else if cfg.AutoRestartOnCrash && rt.UserRequestedRun && !rt.Connected &&
						!rt.DisconnectedAt.IsZero() && now.Sub(rt.DisconnectedAt) >= 45*time.Second &&
						rt.StatusCode != "TARGET_REACHED" && rt.StatusCode != "FATAL_AUTH" && rt.StatusCode != "CAPTCHA_PAUSED" {
						deadPID := rt.PID
						rt.PID = 0
						rt.HWND = 0
						rt.InGame = false
						rt.IsDead = false
						rt.HealReady = false
						rt.RAMMB = 0
						rt.DisconnectedAt = time.Time{}
						rt.NextAutoRestartAt = now.Add(8 * time.Second)
						rt.StatusCode = "FREEZE_RESTART"
						rt.Status = model.TranslateStatus("FREEZE_RESTART", "")
						m.store.AppendLog(acc.Username, "WARN", "Phiên game bị treo (mất IPC > 45s) — tự đóng và mở lại sau 8s.")
						if isSwarm {
							if m.swarm != nil {
								m.swarm.StopAccount(acc.ID)
							}
						} else {
							go launcher.KillProcess(deadPID)
						}
						changed = true
					} else if n%5 == 0 {
						if isSwarm {
							if swarmActive > 0 {
								per := swarmTotalMB / swarmActive
								if per < 1 {
									per = 1
								}
								rt.RAMMB = per
							}
						} else {
							rt.RAMMB = launcher.GetProcessMemoryMB(rt.PID)
							if !rt.WindowVisible {
								launcher.EmptyWorkingSet(rt.PID)
							}
						}
						changed = true
					}
				} else if cfg.AutoRestartOnCrash && rt.UserRequestedRun && !rt.NextAutoRestartAt.IsZero() && now.After(rt.NextAutoRestartAt) {
					rt.NextAutoRestartAt = now.Add(15 * time.Second)
					toRestart = append(toRestart, restartItem{acc: acc, mode: rt.RunMode})
				}
				m.mu.Unlock()
			}
			for _, item := range toRestart {
				m.startSingle(item.acc, cfg, item.mode)
				changed = true
			}
			m.mu.RLock()
			deadVictim := m.hasAnyDeadVictimLocked()
			m.mu.RUnlock()
			if deadVictim || n%5 == 0 {
				m.BroadcastAllServers(false)
			}
			if changed {
				m.emit()
			}
		}
	}
}

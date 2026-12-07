package hub

import (
	"bufio"
	"encoding/json"
	"fmt"
	"net"
	"strings"
	"sync"
	"time"

	"auto-giam-sm/internal/model"
)

type TelemetryMsg struct {
	Type          string  `json:"type"`
	AccountID     string  `json:"account_id"`
	Username      string  `json:"username"`
	Role          string  `json:"role"`
	CharID        int     `json:"char_id"`
	CharName      string  `json:"char_name"`
	PosX          int     `json:"pos_x"`
	PosY          int     `json:"pos_y"`
	PID           uint32  `json:"pid"`
	InGame        bool    `json:"in_game"`
	IsDead        bool    `json:"is_dead"`
	HealReady     bool    `json:"heal_ready"`
	HealCdMs      int     `json:"heal_cd_ms"`
	AutoEnabled   bool    `json:"auto_enabled"`
	State         string  `json:"state"`
	StatusCode    string  `json:"status_code"`
	Status        string  `json:"status"`
	MapID         int     `json:"map_id"`
	MapName       string  `json:"map_name"`
	ZoneID        int     `json:"zone_id"`
	OtherPlayers  int     `json:"other_players"`
	CFlag         int     `json:"c_flag"`
	HP            int64   `json:"hp"`
	HPMax         int64   `json:"hp_max"`
	MP            int64   `json:"mp"`
	MPMax         int64   `json:"mp_max"`
	Damage        int64   `json:"damage"`
	Defense       int     `json:"defense"`
	Crit          int     `json:"crit"`
	Potential     int64   `json:"potential"`
	HasYardat        bool    `json:"has_yardat"`
	WearingYardat    bool    `json:"wearing_yardat"`
	WearingInvisible bool    `json:"wearing_invisible"`
	SpotReady        bool    `json:"spot_ready"`
	PetDead          bool    `json:"pet_dead"`
	PetHP            int64   `json:"pet_hp"`
	PetPower         int64   `json:"pet_power"`
	GameSpeed        float64 `json:"game_speed"`
	CurrentPower  int64   `json:"current_power"`
	InitialPower  int64   `json:"initial_power"`
	ReducedPower  int64   `json:"reduced_power"`
	LastDrop      int64   `json:"last_drop"`
	DeathCount    int     `json:"death_count"`
	DropPerMin    int64   `json:"drop_per_min"`
	TargetPower   int64   `json:"target_power"`
	Level         string  `json:"level"`
	Message       string  `json:"message"`
	RequestID     string  `json:"request_id"`
	ImageBase64   string  `json:"image_b64"`
	CaptchaHint   string  `json:"hint"`
}

type PartySyncPayload struct {
	TargetMapID      int      `json:"target_map_id"`
	TargetZoneID     int      `json:"target_zone_id"`
	AnchorCharID     int      `json:"anchor_char_id"`
	AnchorUsername   string   `json:"anchor_username"`
	AnchorCharName   string   `json:"anchor_char_name"`
	AnchorMapID      int      `json:"anchor_map_id"`
	AnchorZoneID     int      `json:"anchor_zone_id"`
	AnchorReady      bool     `json:"anchor_ready"`
	HasActiveKep     bool     `json:"has_active_kep"`
	KepCharIDs       []int    `json:"kep_char_ids"`
	ReadyKepCount    int      `json:"ready_kep_count"`
	VictimCharID     int      `json:"victim_char_id"`
	VictimUsername   string   `json:"victim_username"`
	VictimCharName   string   `json:"victim_char_name"`
	VictimDead       bool     `json:"victim_dead"`
	VictimPetDead    bool     `json:"victim_pet_dead"`
	ReviveTarget     string   `json:"revive_target"`
	VictimX          int      `json:"victim_x"`
	VictimY          int      `json:"victim_y"`
	ReviveAssigneeID string   `json:"revive_assignee_id"`
	VictimCharIDs    []int    `json:"victim_char_ids"`
	VictimNames      []string `json:"victim_names"`
	AllyCharIDs      []int    `json:"ally_char_ids"`
	AllyNames        []string `json:"ally_names"`
}

type Callbacks struct {
	FindPassword   func(accountID string) string
	OnHello        func(accountID string, pid uint32)
	OnTelemetry    func(msg TelemetryMsg)
	OnLog          func(source, level, message string)
	OnDisconnect   func(accountID, reason string)
	OnCaptchaSolve func(accountID, reqID, imgB64, hint string)
	OnServerMaint  func(accountID, username, rawMsg string)
}

type clientConn struct {
	conn           net.Conn
	writeMu        sync.Mutex
	accountID      string
	lastSeen       time.Time
	lastAuthResend time.Time
	closed         bool
}

type Hub struct {
	cb       Callbacks
	ln       net.Listener
	port     int
	mu       sync.RWMutex
	sessions map[string]*clientConn
	stopCh   chan struct{}
	stopOnce sync.Once
}

func New(cb Callbacks) *Hub {
	return &Hub{
		cb:       cb,
		sessions: make(map[string]*clientConn),
		stopCh:   make(chan struct{}),
	}
}

func (h *Hub) Start(port int) (int, error) {
	addr := fmt.Sprintf("127.0.0.1:%d", port)
	ln, err := net.Listen("tcp", addr)
	if err != nil && port > 0 {
		ln, err = net.Listen("tcp", "127.0.0.1:0")
	}
	if err != nil {
		return 0, err
	}
	h.ln = ln
	h.port = ln.Addr().(*net.TCPAddr).Port
	go h.acceptLoop()
	return h.port, nil
}

func (h *Hub) Port() int { return h.port }

func (h *Hub) Stop() {
	h.stopOnce.Do(func() {
		close(h.stopCh)
		if h.ln != nil {
			_ = h.ln.Close()
		}
		h.mu.Lock()
		for id, s := range h.sessions {
			_ = s.conn.Close()
			delete(h.sessions, id)
		}
		h.mu.Unlock()
	})
}

func (h *Hub) IsConnected(accountID string) bool {
	h.mu.RLock()
	defer h.mu.RUnlock()
	_, ok := h.sessions[accountID]
	return ok
}

func (h *Hub) SweepStale(timeout time.Duration) {
	now := time.Now()
	var stale []string
	h.mu.Lock()
	for id, s := range h.sessions {
		if now.Sub(s.lastSeen) > timeout {
			_ = s.conn.Close()
			delete(h.sessions, id)
			stale = append(stale, id)
		}
	}
	h.mu.Unlock()
	for _, id := range stale {
		if h.cb.OnDisconnect != nil {
			h.cb.OnDisconnect(id, "Quá thời gian phản hồi")
		}
	}
}

func (h *Hub) SendAuthInit(accountID, password string) bool {
	return h.sendJSON(accountID, map[string]any{"cmd": "auth_init", "password": password})
}

func (h *Hub) SendSetAuto(accountID string, enabled bool) bool {
	return h.sendJSON(accountID, map[string]any{"cmd": "set_auto", "enabled": enabled})
}

func (h *Hub) SendResetStats(accountID string) bool {
	return h.sendJSON(accountID, map[string]any{"cmd": "reset_stats"})
}

func (h *Hub) SendGoMap(accountID string, mapID int) bool {
	return h.sendJSON(accountID, map[string]any{"cmd": "go_map", "map_id": mapID})
}

func (h *Hub) SendQuit(accountID string) bool {
	return h.sendJSON(accountID, map[string]any{"cmd": "quit"})
}

func (h *Hub) SendCaptchaAnswer(accountID, reqID, answer, errMsg string) bool {
	return h.sendJSON(accountID, map[string]any{
		"cmd":        "captcha_answer",
		"request_id": reqID,
		"answer":     answer,
		"error":      errMsg,
	})
}

func (h *Hub) SendUpdateConfig(accountID string, cfg model.AppSettings, acc model.Account) bool {
	effTarget := acc.TargetPower
	if effTarget <= 0 {
		effTarget = cfg.TargetPower
	}
	effMap := acc.ResolveTargetMap(cfg.TargetMap)
	return h.sendJSON(accountID, map[string]any{
		"cmd":                 "update_config",
		"role":                model.NormalizeRole(acc.Role),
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
		"victim_x":            cfg.VictimX,
		"victim_y":            cfg.VictimY,
		"victim_hug_mob":      cfg.VictimHugMobIfIdle,
		"victim_use_yardat":   cfg.VictimUseYardat,
		"victim_pick_gold":    cfg.VictimAutoPickGold,
		"victim_fallback_sec": cfg.VictimFallbackHomeSec,
		"target_power":        effTarget,
		"fast_future":         cfg.FastFutureShip,
		"use_capsule":         cfg.UseCapsule,
		"auto_captcha":        cfg.AutoCaptchaEnabled,
		"boss_dodge":          cfg.BossDodgeEnabled,
		"black_screen":        cfg.BlackScreenMode,
		"reduce_gfx":          cfg.ReduceGfx,
		"map_delay":           cfg.MapDelayMs,
		"fps":                 cfg.TargetFps,
		"game_speed":          cfg.GameSpeed,
		"show_hud":            cfg.ShowHud,
		"privacy_mode":        cfg.PrivacyMode,
		"win_w":               cfg.WindowWidth,
		"win_h":               cfg.WindowHeight,
	})
}

func (h *Hub) SendSyncParty(accountID string, p PartySyncPayload) bool {
	return h.sendJSON(accountID, map[string]any{
		"cmd":                "sync_party",
		"target_map_id":      p.TargetMapID,
		"target_zone_id":     p.TargetZoneID,
		"anchor_char_id":     p.AnchorCharID,
		"anchor_username":    p.AnchorUsername,
		"anchor_char_name":   p.AnchorCharName,
		"anchor_map_id":      p.AnchorMapID,
		"anchor_zone_id":     p.AnchorZoneID,
		"anchor_ready":       p.AnchorReady,
		"has_active_kep":     p.HasActiveKep,
		"kep_char_ids":       p.KepCharIDs,
		"ready_kep_count":    p.ReadyKepCount,
		"victim_char_id":     p.VictimCharID,
		"victim_username":    p.VictimUsername,
		"victim_char_name":   p.VictimCharName,
		"victim_dead":        p.VictimDead,
		"victim_pet_dead":    p.VictimPetDead,
		"revive_target":      p.ReviveTarget,
		"victim_x":           p.VictimX,
		"victim_y":           p.VictimY,
		"revive_assignee_id": p.ReviveAssigneeID,
		"victim_char_ids":    p.VictimCharIDs,
		"victim_names":       p.VictimNames,
		"ally_char_ids":      p.AllyCharIDs,
		"ally_names":         p.AllyNames,
	})
}

func (h *Hub) sendJSON(accountID string, payload any) bool {
	h.mu.RLock()
	s := h.sessions[accountID]
	h.mu.RUnlock()
	if s == nil {
		return false
	}
	b, err := json.Marshal(payload)
	if err != nil {
		return false
	}
	b = append(b, '\n')
	s.writeMu.Lock()
	defer s.writeMu.Unlock()
	if s.closed {
		return false
	}
	_ = s.conn.SetWriteDeadline(time.Now().Add(2 * time.Second))
	_, err = s.conn.Write(b)
	return err == nil
}

func (h *Hub) acceptLoop() {
	for {
		conn, err := h.ln.Accept()
		if err != nil {
			select {
			case <-h.stopCh:
				return
			default:
				continue
			}
		}
		go h.handleConn(conn)
	}
}

func (h *Hub) handleConn(conn net.Conn) {
	sess := &clientConn{conn: conn, lastSeen: time.Now()}
	defer func() {
		sess.writeMu.Lock()
		sess.closed = true
		sess.writeMu.Unlock()
		_ = conn.Close()
		if sess.accountID != "" {
			removed := false
			h.mu.Lock()
			if h.sessions[sess.accountID] == sess {
				delete(h.sessions, sess.accountID)
				removed = true
			}
			h.mu.Unlock()
			if removed && h.cb.OnDisconnect != nil {
				h.cb.OnDisconnect(sess.accountID, "Mất kết nối socket")
			}
		}
	}()

	scanner := bufio.NewScanner(conn)
	scanner.Buffer(make([]byte, 8192), 256*1024)
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if line == "" {
			continue
		}
		sess.lastSeen = time.Now()
		var msg TelemetryMsg
		if err := json.Unmarshal([]byte(line), &msg); err != nil {
			continue
		}
		if strings.TrimSpace(msg.AccountID) == "" {
			continue
		}
		switch strings.ToLower(msg.Type) {
		case "hello":
			sess.accountID = msg.AccountID
			h.mu.Lock()
			prev := h.sessions[msg.AccountID]
			h.sessions[msg.AccountID] = sess
			h.mu.Unlock()
			if prev != nil && prev != sess {
				_ = prev.conn.Close()
			}
			if h.cb.FindPassword != nil {
				if pwd := h.cb.FindPassword(msg.AccountID); pwd != "" {
					h.SendAuthInit(msg.AccountID, pwd)
				}
			}
			if h.cb.OnHello != nil && prev != sess {
				h.cb.OnHello(msg.AccountID, msg.PID)
			}
		case "telemetry":
			if strings.EqualFold(msg.StatusCode, "WAIT_CREDENTIALS") && time.Since(sess.lastAuthResend) >= 3*time.Second {
				if h.cb.FindPassword != nil {
					if pwd := h.cb.FindPassword(msg.AccountID); pwd != "" {
						sess.lastAuthResend = time.Now()
						h.SendAuthInit(msg.AccountID, pwd)
					}
				}
			}
			if h.cb.OnTelemetry != nil {
				h.cb.OnTelemetry(msg)
			}
		case "log":
			if h.cb.OnLog != nil {
				src := msg.Username
				if src == "" {
					src = msg.AccountID
				}
				h.cb.OnLog(src, msg.Level, msg.Message)
			}
		case "captcha_solve":
			if h.cb.OnCaptchaSolve != nil {
				h.cb.OnCaptchaSolve(msg.AccountID, msg.RequestID, msg.ImageBase64, msg.CaptchaHint)
			}
		case "server_maint":
			if h.cb.OnServerMaint != nil {
				src := msg.Username
				if src == "" {
					src = msg.AccountID
				}
				h.cb.OnServerMaint(msg.AccountID, src, msg.Message)
			}
		}
	}
}

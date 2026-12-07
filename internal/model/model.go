package model

import (
	"math"
	"strings"
	"time"
)

const (
	RoleVictim = "victim"
	RoleKep    = "kep"

	VictimModeKepRevive = "kep_revive"
	VictimModeHomeTele  = "home_tele"

	ReviveTargetChar = "char"
	ReviveTargetPet  = "pet"
	ReviveTargetBoth = "both"
)

type ServerEntry struct {
	Index int    `json:"index"`
	ID    string `json:"id"`
	Name  string `json:"name"`
	Host  string `json:"host"`
	Port  int    `json:"port"`
}

type MapEntry struct {
	MapID int    `json:"map_id"`
	Name  string `json:"name"`
}

type Account struct {
	ID          string `json:"Id"`
	Username    string `json:"Username"`
	Password    string `json:"Password"`
	ServerID    string `json:"ServerId"`
	Role        string `json:"Role"`
	CustomMapID int    `json:"CustomMapId"`
	UseProxy    bool   `json:"UseProxy"`
	Proxy       string `json:"Proxy"`
	TargetPower int64  `json:"TargetPower"`
}

type AccountView struct {
	ID          string `json:"id"`
	Username    string `json:"username"`
	HasPassword bool   `json:"has_password"`
	ServerID    string `json:"server_id"`
	ServerName  string `json:"server_name"`
	Role        string `json:"role"`
	RoleDisplay string `json:"role_display"`
	CustomMapID int    `json:"custom_map_id"`
	UseProxy    bool   `json:"use_proxy"`
	Proxy       string `json:"proxy"`
	TargetPower int64  `json:"target_power"`
}

type AccountRuntime struct {
	AccountID         string    `json:"account_id"`
	AutoEnabled       bool      `json:"auto_enabled"`
	UserRequestedRun  bool      `json:"user_requested_run"`
	NextAutoRestartAt time.Time `json:"-"`
	DisconnectedAt    time.Time `json:"-"`
	PID               uint32    `json:"pid"`
	RunMode           string    `json:"run_mode"`
	HWND              uintptr   `json:"-"`
	WindowVisible     bool      `json:"window_visible"`
	RAMMB             int       `json:"ram_mb"`
	InGame            bool      `json:"in_game"`
	IsDead            bool      `json:"is_dead"`
	HealReady         bool      `json:"heal_ready"`
	HealCdMs          int       `json:"heal_cd_ms"`
	CharID            int       `json:"char_id"`
	CharName          string    `json:"char_name"`
	PosX              int       `json:"pos_x"`
	PosY              int       `json:"pos_y"`
	MapID             int       `json:"map_id"`
	MapName           string    `json:"map_name"`
	ZoneID            int       `json:"zone_id"`
	OtherPlayers      int       `json:"other_players"`
	CFlag             int       `json:"c_flag"`
	HP                int64     `json:"hp"`
	HPMax             int64     `json:"hp_max"`
	MP                int64     `json:"mp"`
	MPMax             int64     `json:"mp_max"`
	Damage            int64     `json:"damage"`
	Defense           int       `json:"defense"`
	Crit              int       `json:"crit"`
	Potential         int64     `json:"potential"`
	HasYardat         bool      `json:"has_yardat"`
	WearingYardat     bool      `json:"wearing_yardat"`
	WearingInvisible  bool      `json:"wearing_invisible"`
	SpotReady         bool      `json:"spot_ready"`
	PetDead           bool      `json:"pet_dead"`
	PetHP             int64     `json:"pet_hp"`
	PetPower          int64     `json:"pet_power"`
	GameSpeed         float64   `json:"game_speed"`
	CurrentPower      int64     `json:"current_power"`
	InitialPower      int64     `json:"initial_power"`
	ReducedPower      int64     `json:"reduced_power"`
	LastDrop          int64     `json:"last_drop"`
	DeathCount        int       `json:"death_count"`
	DropPerMin        int64     `json:"drop_per_min"`
	StatusCode        string    `json:"status_code"`
	Status            string    `json:"status"`
	Connected         bool      `json:"connected"`
	LastSeenUnixMs    int64     `json:"last_seen_ms"`
}

type AppSettings struct {
	// Map & Khu cố định (chung cho đội hình 14 Acc Kẹp + 1 Acc Giảm SM)
	TargetMap  int `json:"TargetMap"`
	TargetZone int `json:"TargetZone"`

	// Cài đặt riêng Acc Kẹp (14 Namek hồi sinh tuần tự)
	AutoMobSpot        bool   `json:"AutoMobSpot"`
	KepX               int    `json:"KepX"`
	KepY               int    `json:"KepY"`
	KepAntiAfkMode     string `json:"KepAntiAfkMode"` // wiggle | jump | none
	KepAutoEatBean     bool   `json:"KepAutoEatBean"`
	KepAutoAskClanBean bool   `json:"KepAutoAskClanBean"`
	KepUseYardat       bool   `json:"KepUseYardat"`
	KepUseInvisible    bool   `json:"KepUseInvisible"`
	KepFastFuture      bool   `json:"KepFastFuture"`

	// Cài đặt riêng Acc Giảm SM
	VictimMode            string `json:"VictimMode"`   // kep_revive | home_tele
	ReviveTarget          string `json:"ReviveTarget"` // char | pet | both
	TargetPower           int64  `json:"TargetPower"`
	VictimX               int    `json:"VictimX"`
	VictimY               int    `json:"VictimY"`
	VictimHugMobIfIdle    bool   `json:"VictimHugMobIfIdle"`
	VictimUseYardat       bool   `json:"VictimUseYardat"`
	VictimAutoPickGold    bool   `json:"VictimAutoPickGold"`
	VictimFallbackHomeSec int    `json:"VictimFallbackHomeSec"`
	UseCapsule            bool   `json:"UseCapsule"`
	FastFutureShip        bool   `json:"FastFutureShip"`

	// An toàn 24/7, Auto Captcha, VPS & Telegram
	BossDodgeEnabled   bool   `json:"BossDodgeEnabled"`
	AutoMaintenance    bool   `json:"AutoMaintenance"`
	AutoCaptchaEnabled bool   `json:"AutoCaptchaEnabled"`
	CaptchaAPIURL      string `json:"CaptchaAPIURL"`
	CaptchaAPIKey      string `json:"CaptchaAPIKey"`
	HeadlessMode       bool   `json:"HeadlessMode"`
	BlackScreenMode    bool   `json:"BlackScreenMode"`
	ReduceGfx          bool   `json:"ReduceGfx"`
	MaxTabs            int    `json:"MaxTabs"`
	TelegramEnabled    bool   `json:"TelegramEnabled"`
	TelegramToken      string `json:"TelegramToken"`
	TelegramChatID     string `json:"TelegramChatID"`

	// Cài đặt Hệ thống & Giao diện
	GameSpeed          float64 `json:"GameSpeed"`
	ShowHud            bool    `json:"ShowHud"`
	PrivacyMode        bool    `json:"PrivacyMode"`
	AutoTileOnStart    bool    `json:"AutoTileOnStart"`
	DarkTheme          bool    `json:"DarkTheme"`
	AutoRestartOnCrash bool    `json:"AutoRestartOnCrash"`
	MapDelayMs         int     `json:"MapDelayMs"`
	WindowWidth        int     `json:"WindowWidth"`
	WindowHeight       int     `json:"WindowHeight"`
	TargetFps          int     `json:"TargetFps"`
	IpcPort            int     `json:"IpcPort"`
	UIPort             int     `json:"UIPort"`
	LaunchStaggerMs    int     `json:"LaunchStaggerMs"`
	GameExePath        string  `json:"GameExePath"`
}

type LogEntry struct {
	Time    string `json:"time"`
	Source  string `json:"source"`
	Level   string `json:"level"`
	Message string `json:"message"`
}

func DefaultSettings() AppSettings {
	return AppSettings{
		TargetMap:             92,
		TargetZone:            5,
		AutoMobSpot:           true,
		KepX:                  0,
		KepY:                  0,
		KepAntiAfkMode:        "wiggle",
		KepAutoEatBean:        true,
		KepAutoAskClanBean:    true,
		KepUseYardat:          false,
		KepUseInvisible:       true,
		KepFastFuture:         false,
		VictimMode:            VictimModeKepRevive,
		ReviveTarget:          ReviveTargetChar,
		TargetPower:           0,
		VictimX:               0,
		VictimY:               0,
		VictimHugMobIfIdle:    true,
		VictimUseYardat:       true,
		VictimAutoPickGold:    true,
		VictimFallbackHomeSec: 45,
		UseCapsule:            true,
		FastFutureShip:        false,
		BossDodgeEnabled:      true,
		AutoMaintenance:       true,
		AutoCaptchaEnabled:    true,
		CaptchaAPIURL:         "",
		CaptchaAPIKey:         "",
		HeadlessMode:          false,
		BlackScreenMode:       false,
		ReduceGfx:             false,
		MaxTabs:               0,
		TelegramEnabled:       false,
		TelegramToken:         "",
		TelegramChatID:        "",
		GameSpeed:             2.0,
		ShowHud:               true,
		AutoTileOnStart:       true,
		DarkTheme:             true,
		AutoRestartOnCrash:    true,
		MapDelayMs:            220,
		WindowWidth:           480,
		WindowHeight:          320,
		TargetFps:             35,
		IpcPort:               20311,
		UIPort:                20312,
		LaunchStaggerMs:       1200,
		GameExePath:           `game\NroClient250.exe`,
	}
}

func (s *AppSettings) Normalize() {
	if !IsKnownMap(s.TargetMap) {
		s.TargetMap = 92
	}
	if s.TargetZone < 0 {
		s.TargetZone = 0
	}
	if s.TargetZone > 200 {
		s.TargetZone = 200
	}
	if s.KepX < 0 {
		s.KepX = 0
	}
	if s.KepY < 0 {
		s.KepY = 0
	}
	if s.VictimX < 0 {
		s.VictimX = 0
	}
	if s.VictimY < 0 {
		s.VictimY = 0
	}
	switch strings.ToLower(strings.TrimSpace(s.KepAntiAfkMode)) {
	case "wiggle", "jump", "none":
		s.KepAntiAfkMode = strings.ToLower(strings.TrimSpace(s.KepAntiAfkMode))
	default:
		s.KepAntiAfkMode = "wiggle"
	}
	switch strings.ToLower(strings.TrimSpace(s.VictimMode)) {
	case VictimModeKepRevive, VictimModeHomeTele:
		s.VictimMode = strings.ToLower(strings.TrimSpace(s.VictimMode))
	default:
		s.VictimMode = VictimModeKepRevive
	}
	switch strings.ToLower(strings.TrimSpace(s.ReviveTarget)) {
	case ReviveTargetChar, ReviveTargetPet, ReviveTargetBoth:
		s.ReviveTarget = strings.ToLower(strings.TrimSpace(s.ReviveTarget))
	default:
		s.ReviveTarget = ReviveTargetChar
	}
	if s.TargetPower < 0 {
		s.TargetPower = 0
	}
	if s.VictimFallbackHomeSec < 0 {
		s.VictimFallbackHomeSec = 0
	}
	if s.VictimFallbackHomeSec > 600 {
		s.VictimFallbackHomeSec = 600
	}
	if s.MaxTabs < 0 {
		s.MaxTabs = 0
	}
	if s.MaxTabs > 100 {
		s.MaxTabs = 100
	}
	s.CaptchaAPIURL = strings.TrimSpace(s.CaptchaAPIURL)
	s.CaptchaAPIKey = strings.TrimSpace(s.CaptchaAPIKey)
	s.TelegramToken = strings.TrimSpace(s.TelegramToken)
	s.TelegramChatID = strings.TrimSpace(s.TelegramChatID)
	if math.IsNaN(s.GameSpeed) || math.IsInf(s.GameSpeed, 0) || s.GameSpeed <= 0 {
		s.GameSpeed = 2.0
	}
	if s.GameSpeed < 1.0 {
		s.GameSpeed = 1.0
	}
	if s.GameSpeed > 3.0 {
		s.GameSpeed = 3.0
	}
	s.GameSpeed = math.Round(s.GameSpeed*10) / 10
	s.MapDelayMs = clampInt(s.MapDelayMs, 100, 10000, 220)
	s.WindowWidth = clampInt(s.WindowWidth, 320, 1920, 480)
	s.WindowHeight = clampInt(s.WindowHeight, 240, 1080, 320)
	s.TargetFps = clampInt(s.TargetFps, 5, 60, 35)
	if s.IpcPort < 1024 || s.IpcPort > 65535 {
		s.IpcPort = 20311
	}
	if s.UIPort < 1024 || s.UIPort > 65535 {
		s.UIPort = 20312
	}
	s.LaunchStaggerMs = clampInt(s.LaunchStaggerMs, 200, 30000, 1200)
	if strings.TrimSpace(s.GameExePath) == "" || !strings.HasSuffix(strings.ToLower(strings.TrimSpace(s.GameExePath)), "nroclient250.exe") {
		s.GameExePath = `game\NroClient250.exe`
	}
}

func clampInt(v, minV, maxV, def int) int {
	if v == 0 {
		return def
	}
	if v < minV {
		return minV
	}
	if v > maxV {
		return maxV
	}
	return v
}

func NormalizeRole(role string) string {
	r := strings.ToLower(strings.TrimSpace(role))
	if r == RoleKep || r == "pem" || r == "buff" || r == "namek" {
		return RoleKep
	}
	return RoleVictim
}

func (a Account) IsKep() bool {
	return NormalizeRole(a.Role) == RoleKep
}

func (a Account) ResolveTargetMap(defaultMap int) int {
	if a.CustomMapID >= 0 && IsKnownMap(a.CustomMapID) {
		return a.CustomMapID
	}
	return defaultMap
}

func (a Account) ToView() AccountView {
	sv := FindServer(a.ServerID)
	role := NormalizeRole(a.Role)
	roleLabel := "Giảm SM"
	if role == RoleKep {
		roleLabel = "Acc Kẹp"
	}
	return AccountView{
		ID:          a.ID,
		Username:    a.Username,
		HasPassword: a.Password != "",
		ServerID:    sv.ID,
		ServerName:  sv.Name,
		Role:        role,
		RoleDisplay: roleLabel,
		CustomMapID: a.CustomMapID,
		UseProxy:    a.UseProxy,
		Proxy:       a.Proxy,
		TargetPower: a.TargetPower,
	}
}

func NewDefaultRuntime(accountID string) AccountRuntime {
	return AccountRuntime{
		AccountID:     accountID,
		AutoEnabled:   true,
		WindowVisible: true,
		MapID:         -1,
		ZoneID:        -1,
		GameSpeed:     2.0,
		StatusCode:    "IDLE",
		Status:        "Chờ chạy",
	}
}

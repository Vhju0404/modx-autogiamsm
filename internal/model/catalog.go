package model

import (
	"strings"
	"sync"
)

// OfficialServers danh sách 21 cụm Server NRO chuẩn Teamobi theo NRlink2.
var OfficialServers = []ServerEntry{
	{0, "sv1", "Vũ Trụ 1", "dragon1.teamobi.com", 14445},
	{1, "sv2", "Vũ Trụ 2", "dragon2.teamobi.com", 14445},
	{2, "sv3", "Vũ Trụ 3", "dragon3.teamobi.com", 14445},
	{3, "sv4", "Vũ Trụ 4", "dragon4.teamobi.com", 14445},
	{4, "sv5", "Vũ Trụ 5", "dragon5.teamobi.com", 14445},
	{5, "sv6", "Vũ Trụ 6", "dragon6.teamobi.com", 14445},
	{6, "sv7", "Vũ Trụ 7", "dragon7.teamobi.com", 14445},
	{7, "sv8", "Vũ Trụ 8", "dragon10.teamobi.com", 14446},
	{8, "sv9", "Vũ Trụ 9", "dragon10.teamobi.com", 14447},
	{9, "sv10", "Vũ Trụ 10", "dragon10.teamobi.com", 14445},
	{10, "sv11", "Vũ Trụ 11", "dragon11.teamobi.com", 14445},
	{11, "sv12", "Vũ Trụ 12", "dragon12.teamobi.com", 14445},
	{12, "sv13", "Vũ Trụ 13", "dragon13.teamobi.com", 14446},
	{13, "sv14", "Vũ Trụ 14", "dragon14.teamobi.com", 18001},
	{14, "sv15", "Vũ Trụ 15", "dragon15.teamobi.com", 14445},
	{15, "super1", "Super 1", "dragon11.teamobi.com", 14446},
	{16, "super2", "Super 2", "dragonsuper.teamobi.com", 17001},
	{17, "super3", "Super 3", "dragonsuper3.teamobi.com", 17001},
	{18, "vip2", "VIP 2", "dragon11.teamobi.com", 18001},
	{19, "u1", "Universe 1", "dragon.indonaga.com", 14445},
	{20, "naga", "Naga", "dragon.indonaga.com", 14446},
}

var (
	serverMu     sync.RWMutex
	activeServer []ServerEntry
)

func init() {
	activeServer = append([]ServerEntry(nil), OfficialServers...)
}

// SetServers cập nhật danh sách server đang dùng (từ servers.json).
func SetServers(list []ServerEntry) {
	serverMu.Lock()
	defer serverMu.Unlock()
	if len(list) == 0 {
		activeServer = append([]ServerEntry(nil), OfficialServers...)
		return
	}
	cp := make([]ServerEntry, len(list))
	copy(cp, list)
	for i := range cp {
		cp[i].Index = i
	}
	activeServer = cp
}

// ListServers trả bản sao danh sách server hiện hành.
func ListServers() []ServerEntry {
	serverMu.RLock()
	defer serverMu.RUnlock()
	cp := make([]ServerEntry, len(activeServer))
	copy(cp, activeServer)
	return cp
}

var SelectableMaps = []MapEntry{
	{92, "Thành phố phía đông (Xên con 1)"},
	{93, "Thành phố phía nam"},
	{94, "Đảo Balê"},
	{96, "Cao nguyên"},
	{97, "Thành phố phía bắc"},
	{98, "Ngọn núi phía bắc"},
	{99, "Thung lũng phía bắc"},
	{100, "Thị trấn Ginder"},
	{102, "Nhà Bunma (Tương Lai)"},
	{103, "Võ đài Xên bọ hung"},
}

func IsKnownMap(mapID int) bool {
	for _, m := range SelectableMaps {
		if m.MapID == mapID {
			return true
		}
	}
	return false
}

func FindServer(raw string) ServerEntry {
	s, ok := TryFindServer(raw)
	if ok {
		return s
	}
	list := ListServers()
	for _, sv := range list {
		if sv.ID == "sv7" {
			return sv
		}
	}
	return list[0]
}

func TryFindServer(raw string) (ServerEntry, bool) {
	q := strings.TrimSpace(raw)
	list := ListServers()
	if q == "" || len(list) == 0 {
		return OfficialServers[0], false
	}
	low := strings.ToLower(q)
	for _, sv := range list {
		if strings.EqualFold(sv.ID, q) || strings.EqualFold(sv.Name, q) {
			return sv, true
		}
	}
	alias := ""
	switch low {
	case "s1", "super 1", "super1":
		alias = "super1"
	case "s2", "super 2", "super2":
		alias = "super2"
	case "s3", "super 3", "super3":
		alias = "super3"
	case "vip 2", "vip2":
		alias = "vip2"
	case "universe 1", "u1":
		alias = "u1"
	case "naga":
		alias = "naga"
	}
	if alias != "" {
		for _, sv := range list {
			if strings.EqualFold(sv.ID, alias) {
				return sv, true
			}
		}
	}
	clean := strings.TrimPrefix(low, "vũ trụ ")
	clean = strings.TrimPrefix(clean, "vu tru ")
	clean = strings.TrimPrefix(clean, "sv")
	clean = strings.TrimSpace(clean)
	if len(clean) >= 1 && len(clean) <= 2 {
		num := 0
		valid := true
		for i := 0; i < len(clean); i++ {
			if clean[i] < '0' || clean[i] > '9' {
				valid = false
				break
			}
			num = num*10 + int(clean[i]-'0')
		}
		if valid && num >= 1 && num <= 15 {
			want := "sv" + clean
			for _, sv := range list {
				if strings.EqualFold(sv.ID, want) {
					return sv, true
				}
			}
		}
	}
	return list[0], false
}

var statusCodeMap = map[string]string{
	"IDLE":              "Chờ chạy",
	"STARTING":          "Đang khởi động game...",
	"INIT":              "Đang khởi tạo client...",
	"CONNECTING":        "Đang kết nối máy chủ...",
	"DOWNLOADING":       "Đang tải dữ liệu game...",
	"WAIT_CREDENTIALS":  "Chờ thông tin đăng nhập từ QLTK...",
	"WAIT_HANDSHAKE":    "Đang bắt tay máy chủ...",
	"LOGGING_IN":        "Đang đăng nhập tài khoản...",
	"IN_GAME":           "Đã vào game",
	"TRAVEL_FUTURE":     "Đang chuyển map...",
	"SELECTING_ZONE":    "Đang tìm khu vắng...",
	"FLAG_BLACK":        "Đang bật cờ đen...",
	"SUICIDE":           "Cờ đen → Tự đánh bản thân",
	"AT_XEN_CON":        "Đang áp sát Xên con (thiếu KI)",
	"RETURNING_HOME":    "Đang về nhà (không ăn đùi gà)...",
	"TARGET_REACHED":    "Hoàn thành (Đạt mốc SM)",
	"KEP_TRAVEL":        "Acc Kẹp: Đang chạy tới map chỉ định...",
	"KEP_ZONE":          "Acc Kẹp: Đang vào khu chỉ định...",
	"KEP_YARDAT":        "Acc Kẹp: Đang tele Yardat vào khu...",
	"KEP_MOVE":          "Acc Kẹp: Đang về tọa độ đứng kẹp...",
	"KEP_AUTO_SPOT":     "Acc Kẹp: Đang chọn vị trí giữa 2 quái...",
	"KEP_INVISIBLE":     "Acc Kẹp: Đang mặc cải trang Vô Hình...",
	"KEP_STANDBY":       "Acc Kẹp: Đang trực hồi sinh...",
	"KEP_COOLDOWN":      "Acc Kẹp: Đang hồi chiêu Trị thương...",
	"KEP_REVIVING":      "Acc Kẹp: Đang hồi sinh Acc Giảm SM...",
	"KEP_REVIVING_PET":  "Acc Kẹp: Đang hồi sinh Đệ tử...",
	"KEP_RETURN_HOME":   "Acc Kẹp: Chết — đang về nhà goback...",
	"KEP_HEAL":          "Acc Kẹp: Đang hồi phục tại nhà...",
	"BOSS_DODGE":        "Phát hiện Boss/PK — tạm né sang khu khác...",
	"VICTIM_TRAVEL":     "Đang chạy tới map chỉ định...",
	"VICTIM_ZONE":       "Đang vào khu chỉ định...",
	"VICTIM_WAIT_ANCHOR": "Chờ Acc Kẹp tới khu để tele Yardat...",
	"VICTIM_YARDAT":     "Đang tele Yardat qua Acc Kẹp...",
	"VICTIM_MOVE":       "Đang về vị trí đứng giảm SM...",
	"VICTIM_STAND":      "Đang đứng chờ quái cắn...",
	"VICTIM_HUG_MOB":    "Đang áp sát quái cho quái cắn...",
	"VICTIM_PICK_GOLD":  "Đang nhặt lại vàng rơi...",
	"VICTIM_DEAD_WAIT":  "Đã chết — nằm im chờ Acc Kẹp hồi sinh...",
	"VICTIM_DEAD_HOME":  "Đã chết — về nhà 1 HP rồi tele Yardat lại...",
	"DISCONNECTED":      "Mất kết nối, đang thử lại...",
	"DISCONNECTED_WAIT": "Mất kết nối — chờ vào lại...",
	"RELOGIN_WAIT":      "Đang online nơi khác — chờ vào lại...",
	"LOGIN_TIMEOUT":     "Quá thời gian đăng nhập — thử lại...",
	"CONNECT_TIMEOUT":   "Hết thời gian kết nối — thử lại...",
	"HANDSHAKE_TIMEOUT": "Bắt tay máy chủ quá lâu — thử lại...",
	"MAINTENANCE_WAIT":  "Máy chủ bảo trì — tạm nghỉ VPS, tự dò 60s...",
	"COOLDOWN_WAIT":     "Chờ hồi đăng nhập...",
	"AUTO_RESTART":      "Game thoát bất thường — chờ mở lại...",
	"FREEZE_RESTART":    "Tab bị treo quá lâu — tự đóng mở lại...",
	"FATAL_AUTH":        "Lỗi đăng nhập tài khoản",
	"PAUSED":            "Tạm dừng auto",
	"CAPTCHA_SOLVING":   "Đang tự giải CAPTCHA...",
	"CAPTCHA_PAUSED":    "CAPTCHA chưa giải được — tạm dừng chờ xử lý",
	"STOPPED":           "Đã dừng",
	"ERROR":             "Lỗi kết nối hoặc cấu hình",
}

func TranslateStatus(code, raw string) string {
	trimmed := strings.TrimSpace(raw)
	if trimmed != "" {
		for _, r := range trimmed {
			if r > 127 {
				return trimmed
			}
		}
	}
	if mapped, ok := statusCodeMap[strings.ToUpper(strings.TrimSpace(code))]; ok {
		return mapped
	}
	if trimmed != "" {
		return trimmed
	}
	return "Đang hoạt động"
}

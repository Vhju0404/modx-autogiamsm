package manager

import (
	"context"
	"fmt"
	"strings"
	"sync"
	"time"

	"auto-giam-sm/internal/captcha"
	"auto-giam-sm/internal/notify"
)

type pendingCaptcha struct {
	reqID   string
	imgB64  string
	hint    string
	savedAt time.Time
}

type captchaGateState struct {
	mu       sync.Mutex
	inFlight map[string]bool
	lastAt   map[string]time.Time
	lastWarn map[string]time.Time
	pending  map[string]pendingCaptcha
}

var globalCaptchaGate = &captchaGateState{
	inFlight: make(map[string]bool),
	lastAt:   make(map[string]time.Time),
	lastWarn: make(map[string]time.Time),
	pending:  make(map[string]pendingCaptcha),
}

// ClearPendingCaptcha xóa ảnh captcha đang treo của 1 tài khoản khi dừng/ngắt kết nối.
func (m *Manager) ClearPendingCaptcha(accountID string) {
	globalCaptchaGate.mu.Lock()
	delete(globalCaptchaGate.pending, accountID)
	delete(globalCaptchaGate.inFlight, accountID)
	globalCaptchaGate.mu.Unlock()
}

// RetryPendingCaptchas giải ngay mọi ảnh captcha còn đang treo sau khi người dùng vừa gắn/lưu API Key.
func (m *Manager) RetryPendingCaptchas() {
	cfg := m.store.GetSettings()
	if !cfg.AutoCaptchaEnabled {
		return
	}
	apiKey := strings.TrimSpace(cfg.CaptchaAPIKey)
	apiURL := captcha.EffectiveURL(cfg.CaptchaAPIURL)
	if apiKey == "" && strings.EqualFold(apiURL, captcha.DefaultAPIURL) {
		return
	}

	now := time.Now()
	type item struct {
		accID string
		pc    pendingCaptcha
	}
	var list []item
	globalCaptchaGate.mu.Lock()
	for accID, pc := range globalCaptchaGate.pending {
		if now.Sub(pc.savedAt) > 4*time.Minute {
			delete(globalCaptchaGate.pending, accID)
			continue
		}
		if globalCaptchaGate.inFlight[accID] {
			continue
		}
		delete(globalCaptchaGate.lastAt, accID)
		list = append(list, item{accID: accID, pc: pc})
	}
	globalCaptchaGate.mu.Unlock()

	for _, it := range list {
		if m.hub != nil && m.hub.IsConnected(it.accID) {
			m.onCaptchaSolve(it.accID, it.pc.reqID, it.pc.imgB64, it.pc.hint)
		}
	}
}

func (m *Manager) onCaptchaSolve(accountID, reqID, imgB64, hint string) {
	acc, ok := m.store.FindAccount(accountID)
	src := accountID
	svName := ""
	if ok {
		src = acc.Username
		svName = acc.ServerID
	}

	// Luôn lưu tạm ảnh mới nhất để tự giải ngay khi người dùng gắn/đổi API Key hoặc bật Auto Captcha.
	if strings.TrimSpace(imgB64) != "" {
		globalCaptchaGate.mu.Lock()
		globalCaptchaGate.pending[accountID] = pendingCaptcha{
			reqID:   reqID,
			imgB64:  imgB64,
			hint:    hint,
			savedAt: time.Now(),
		}
		globalCaptchaGate.mu.Unlock()
	}

	cfg := m.store.GetSettings()
	if !cfg.AutoCaptchaEnabled {
		m.hub.SendCaptchaAnswer(accountID, reqID, "", "Auto Captcha đang tắt trong cài đặt")
		m.store.AppendLog("CAPTCHA", "WARN", fmt.Sprintf("%s: phát hiện Captcha nhưng Auto Captcha đang tắt (bật & Lưu sẽ tự giải ngay)", src))
		m.emit()
		return
	}

	apiKey := strings.TrimSpace(cfg.CaptchaAPIKey)
	apiURL := captcha.EffectiveURL(cfg.CaptchaAPIURL)
	if apiKey == "" && strings.EqualFold(apiURL, captcha.DefaultAPIURL) {
		globalCaptchaGate.mu.Lock()
		shouldWarn := time.Since(globalCaptchaGate.lastWarn[accountID]) >= 15*time.Second
		if shouldWarn {
			globalCaptchaGate.lastWarn[accountID] = time.Now()
		}
		globalCaptchaGate.mu.Unlock()
		if shouldWarn {
			m.store.AppendLog("CAPTCHA", "WARN", fmt.Sprintf("%s: gặp Captcha nhưng chưa nhập API Key! (Dán key & Lưu sẽ tự giải ngay)", src))
			m.emit()
		}
		m.hub.SendCaptchaAnswer(accountID, reqID, "", "Chưa nhập API Key Captcha")
		return
	}

	globalCaptchaGate.mu.Lock()
	if globalCaptchaGate.inFlight[accountID] || time.Since(globalCaptchaGate.lastAt[accountID]) < 2500*time.Millisecond {
		globalCaptchaGate.mu.Unlock()
		return
	}
	globalCaptchaGate.inFlight[accountID] = true
	globalCaptchaGate.lastAt[accountID] = time.Now()
	globalCaptchaGate.mu.Unlock()

	go func() {
		defer func() {
			globalCaptchaGate.mu.Lock()
			delete(globalCaptchaGate.inFlight, accountID)
			globalCaptchaGate.mu.Unlock()
		}()

		ctx, cancel := context.WithTimeout(context.Background(), 18*time.Second)
		defer cancel()

		ans, ms, err := captcha.SolveBase64(ctx, cfg.CaptchaAPIURL, cfg.CaptchaAPIKey, imgB64)
		if err != nil {
			errMsg := strings.TrimSpace(err.Error())
			m.hub.SendCaptchaAnswer(accountID, reqID, "", errMsg)
			m.store.AppendLog("CAPTCHA", "WARN", fmt.Sprintf("%s: giải Captcha thất bại (%dms): %s", src, ms, errMsg))
			if cfg.TelegramEnabled {
				go m.telegram.Send(cfg.TelegramToken, cfg.TelegramChatID, "cap_err_"+accountID, 5*time.Minute,
					notify.FormatAlert(svName, "Auto Captcha lỗi", fmt.Sprintf("Tài khoản %s: %s", src, errMsg)))
			}
			m.emit()
			return
		}

		globalCaptchaGate.mu.Lock()
		delete(globalCaptchaGate.pending, accountID)
		globalCaptchaGate.mu.Unlock()

		m.hub.SendCaptchaAnswer(accountID, reqID, ans, "")
		m.store.AppendLog("CAPTCHA", "INFO", fmt.Sprintf("%s: giải Captcha thành công → %s (%dms)", src, ans, ms))
		m.emit()
	}()
}

package manager

import (
	"context"
	"fmt"
	"strings"
	"time"

	"auto-giam-sm/internal/captcha"
	"auto-giam-sm/internal/notify"
)

func (m *Manager) onCaptchaSolve(accountID, reqID, imgB64, hint string) {
	acc, ok := m.store.FindAccount(accountID)
	src := accountID
	svName := ""
	if ok {
		src = acc.Username
		svName = acc.ServerID
	}

	cfg := m.store.GetSettings()
	if !cfg.AutoCaptchaEnabled {
		m.hub.SendCaptchaAnswer(accountID, reqID, "", "Auto Captcha đang tắt trong cài đặt")
		m.store.AppendLog("CAPTCHA", "WARN", fmt.Sprintf("%s: phát hiện Captcha nhưng Auto Captcha đang tắt", src))
		m.emit()
		return
	}

	go func() {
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

		m.hub.SendCaptchaAnswer(accountID, reqID, ans, "")
		m.store.AppendLog("CAPTCHA", "INFO", fmt.Sprintf("%s: giải Captcha thành công → %s (%dms)", src, ans, ms))
		m.emit()
	}()
}

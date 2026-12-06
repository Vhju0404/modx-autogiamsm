package main

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"time"

	"auto-giam-sm/internal/captcha"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/notify"
	"auto-giam-sm/internal/proxy"
)

func (a *App) handleCheckCaptcha(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var req struct {
		URL string `json:"url"`
		Key string `json:"key"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu không hợp lệ"})
		return
	}
	cfg := a.store.GetSettings()
	rawURL := strings.TrimSpace(req.URL)
	if rawURL == "" {
		rawURL = cfg.CaptchaAPIURL
	}
	apiKey := strings.TrimSpace(req.Key)
	if apiKey == "" {
		apiKey = cfg.CaptchaAPIKey
	}
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	defer cancel()
	res := captcha.CheckKey(ctx, rawURL, apiKey)
	writeJSON(w, http.StatusOK, res)
}

func (a *App) handleServers(w http.ResponseWriter, r *http.Request) {
	switch r.Method {
	case http.MethodGet:
		writeJSON(w, http.StatusOK, a.store.ListServers())
	case http.MethodPost, http.MethodPut:
		var req model.ServerEntry
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu server không hợp lệ"})
			return
		}
		saved, err := a.store.UpsertServer(req)
		if err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": err.Error()})
			return
		}
		a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã lưu máy chủ %s (%s:%d).", saved.Name, saved.Host, saved.Port))
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, map[string]any{"server": saved, "servers": a.store.ListServers()})
	case http.MethodDelete:
		id := strings.TrimSpace(r.URL.Query().Get("id"))
		if id == "" {
			var req struct {
				ID string `json:"id"`
			}
			_ = json.NewDecoder(r.Body).Decode(&req)
			id = strings.TrimSpace(req.ID)
		}
		if err := a.store.DeleteServer(id); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": err.Error()})
			return
		}
		a.store.AppendLog("QLTK", "INFO", "Đã xóa máy chủ "+id+".")
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, map[string]any{"ok": true, "servers": a.store.ListServers()})
	default:
		w.WriteHeader(http.StatusMethodNotAllowed)
	}
}

func (a *App) handleResetServers(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if err := a.store.ResetOfficialServers(); err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]any{"error": err.Error()})
		return
	}
	a.store.AppendLog("QLTK", "INFO", "Đã khôi phục 21 máy chủ NRO mặc định.")
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"ok": true, "servers": a.store.ListServers()})
}

func (a *App) handleCheckProxies(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var req struct {
		Lines    []string `json:"lines"`
		ServerID string   `json:"server_id"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Danh sách proxy không hợp lệ"})
		return
	}
	sv := model.FindServer(req.ServerID)
	ctx, cancel := context.WithTimeout(r.Context(), 25*time.Second)
	defer cancel()
	items := proxy.CheckLines(ctx, req.Lines, sv.Host, sv.Port, 16)
	live, die := 0, 0
	liveLines := make([]string, 0, len(items))
	for _, it := range items {
		if it.Alive {
			live++
			liveLines = append(liveLines, it.Normalized)
		} else {
			die++
		}
	}
	a.store.AppendLog("PROXY", "INFO", fmt.Sprintf("Kiểm tra %d proxy tới %s: %d sống / %d chết.", len(items), sv.Name, live, die))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{
		"items":      items,
		"live":       live,
		"die":        die,
		"live_lines": liveLines,
	})
}

func (a *App) handleTestTelegram(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var req struct {
		Token  string `json:"token"`
		ChatID string `json:"chat_id"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu Telegram không hợp lệ"})
		return
	}
	cfg := a.store.GetSettings()
	tok := strings.TrimSpace(req.Token)
	if tok == "" {
		tok = cfg.TelegramToken
	}
	cid := strings.TrimSpace(req.ChatID)
	if cid == "" {
		cid = cfg.TelegramChatID
	}
	msg := notify.FormatAlert("TEST", "Kết nối Telegram thành công", "Auto Giảm SM 24/7 đã sẵn sàng gửi cảnh báo.")
	if err := a.mgr.Telegram().Send(tok, cid, "", 0, msg); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": err.Error()})
		return
	}
	a.store.AppendLog("TELE", "INFO", "Đã gửi tin nhắn kiểm tra Telegram thành công.")
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"ok": true})
}

func (a *App) handleBulkAccounts(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var req struct {
		IDs        []string `json:"ids"`
		ServerID   string   `json:"server_id"`
		Role       string   `json:"role"`
		ClearProxy bool     `json:"clear_proxy"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu không hợp lệ"})
		return
	}
	changed := a.store.BulkUpdate(req.IDs, req.ServerID, req.Role, req.ClearProxy)
	a.mgr.SyncAllConfigs()
	a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã cập nhật hàng loạt %d tài khoản.", changed))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"changed": changed})
}

package main

import (
	"encoding/json"
	"fmt"
	"io/fs"
	"net/http"
	"strings"
	"time"

	"auto-giam-sm/internal/launcher"
	"auto-giam-sm/internal/model"
)

func (a *App) buildHTTPHandler(staticFS fs.FS) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("/favicon.ico", func(w http.ResponseWriter, r *http.Request) {
		if len(appIconBytes) == 0 {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		w.Header().Set("Content-Type", "image/x-icon")
		w.Header().Set("Cache-Control", "public, max-age=86400")
		_, _ = w.Write(appIconBytes)
	})
	mux.Handle("/", http.FileServer(http.FS(staticFS)))

	mux.HandleFunc("/api/bootstrap", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, http.StatusOK, a.Bootstrap())
	})

	mux.HandleFunc("/api/events", a.handleSSE)
	mux.HandleFunc("/api/accounts", a.handleAccounts)
	mux.HandleFunc("/api/accounts/import", a.handleImportAccounts)
	mux.HandleFunc("/api/accounts/delete", a.handleDeleteAccounts)
	mux.HandleFunc("/api/actions", a.handleActions)
	mux.HandleFunc("/api/settings", a.handleSettings)
	mux.HandleFunc("/api/coords/capture", a.handleCaptureCoords)
	mux.HandleFunc("/api/proxies/assign", a.handleAssignProxies)
	mux.HandleFunc("/api/proxies/check", a.handleCheckProxies)
	mux.HandleFunc("/api/captcha/check", a.handleCheckCaptcha)
	mux.HandleFunc("/api/servers", a.handleServers)
	mux.HandleFunc("/api/servers/reset", a.handleResetServers)
	mux.HandleFunc("/api/telegram/test", a.handleTestTelegram)
	mux.HandleFunc("/api/accounts/bulk", a.handleBulkAccounts)
	mux.HandleFunc("/api/logs/clear", func(w http.ResponseWriter, r *http.Request) {
		a.store.ClearLogs()
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	})

	return mux
}

func (a *App) handleSSE(w http.ResponseWriter, r *http.Request) {
	flusher, ok := w.(http.Flusher)
	if !ok {
		http.Error(w, "SSE không hỗ trợ", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "text/event-stream")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("Connection", "keep-alive")

	ch := a.addSSEClient()
	defer a.removeSSEClient(ch)

	if initBytes, err := json.Marshal(a.Snapshot()); err == nil {
		_, _ = fmt.Fprintf(w, "event: snapshot\ndata: %s\n\n", initBytes)
		flusher.Flush()
	}

	for {
		select {
		case <-r.Context().Done():
			return
		case data, open := <-ch:
			if !open {
				return
			}
			_, _ = fmt.Fprintf(w, "event: snapshot\ndata: %s\n\n", data)
			flusher.Flush()
		}
	}
}

type accountReq struct {
	ID          string `json:"id"`
	Username    string `json:"username"`
	Password    string `json:"password"`
	ServerID    string `json:"server_id"`
	Role        string `json:"role"`
	CustomMapID int    `json:"custom_map_id"`
	UseProxy    bool   `json:"use_proxy"`
	Proxy       string `json:"proxy"`
	TargetPower int64  `json:"target_power"`
}

func (a *App) handleAccounts(w http.ResponseWriter, r *http.Request) {
	switch r.Method {
	case http.MethodGet:
		writeJSON(w, http.StatusOK, a.store.ListAccountViews())
	case http.MethodPost:
		var req accountReq
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu không hợp lệ"})
			return
		}
		acc, err := a.store.AddAccount(model.Account{
			Username:    req.Username,
			Password:    req.Password,
			ServerID:    req.ServerID,
			Role:        req.Role,
			CustomMapID: req.CustomMapID,
			UseProxy:    req.UseProxy && strings.TrimSpace(req.Proxy) != "",
			Proxy:       strings.TrimSpace(req.Proxy),
			TargetPower: req.TargetPower,
		})
		if err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": err.Error()})
			return
		}
		a.mgr.BroadcastPartyForServer(acc.ServerID, true)
		a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã thêm %s (%s · %s)", acc.Username, model.FindServer(acc.ServerID).Name, acc.ToView().RoleDisplay))
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, acc.ToView())
	case http.MethodPut:
		var req accountReq
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu không hợp lệ"})
			return
		}
		acc, oldSv, err := a.store.UpdateAccount(model.Account{
			ID:          req.ID,
			Username:    req.Username,
			Password:    req.Password,
			ServerID:    req.ServerID,
			Role:        req.Role,
			CustomMapID: req.CustomMapID,
			UseProxy:    req.UseProxy && strings.TrimSpace(req.Proxy) != "",
			Proxy:       strings.TrimSpace(req.Proxy),
			TargetPower: req.TargetPower,
		})
		if err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]any{"error": err.Error()})
			return
		}
		a.mgr.SyncAccountConfig(acc, oldSv)
		a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã cập nhật %s (%s)", acc.Username, acc.ToView().RoleDisplay))
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, acc.ToView())
	default:
		w.WriteHeader(http.StatusMethodNotAllowed)
	}
}

func (a *App) handleImportAccounts(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Text        string `json:"text"`
		DefaultRole string `json:"default_role"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Dữ liệu không hợp lệ"})
		return
	}
	added, skipped := a.store.ImportText(req.Text, req.DefaultRole)
	a.mgr.BroadcastAllServers(true)
	a.store.AppendLog("IMPORT", "INFO", fmt.Sprintf("Đã nhập %d tài khoản (bỏ qua %d dòng).", added, skipped))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"added": added, "skipped": skipped})
}

func (a *App) handleDeleteAccounts(w http.ResponseWriter, r *http.Request) {
	var req struct {
		IDs []string `json:"ids"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil || len(req.IDs) == 0 {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Chưa chọn tài khoản để xóa"})
		return
	}
	a.mgr.OnAccountsDeleted(req.IDs)
	removed := a.store.DeleteAccounts(req.IDs)
	a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã xóa %d tài khoản.", removed))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"removed": removed})
}

func (a *App) handleActions(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Action string   `json:"action"`
		IDs    []string `json:"ids"`
		Mode   string   `json:"mode"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Yêu cầu không hợp lệ"})
		return
	}
	switch req.Action {
	case "start":
		go a.mgr.StartAccountsWithMode(req.IDs, req.Mode)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "stop":
		go a.mgr.StopAccounts(req.IDs)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "reset":
		go a.mgr.ResetAccounts(req.IDs)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "auto_on":
		a.mgr.SetAuto(req.IDs, true)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "auto_off":
		a.mgr.SetAuto(req.IDs, false)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "show":
		n := a.mgr.SetWindowVisibility(req.IDs, true)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true, "changed": n})
	case "hide":
		n := a.mgr.SetWindowVisibility(req.IDs, false)
		writeJSON(w, http.StatusOK, map[string]any{"ok": true, "changed": n})
	case "tile":
		n := a.mgr.TileWindows()
		a.store.AppendLog("QLTK", "INFO", fmt.Sprintf("Đã xếp lưới %d cửa sổ game.", n))
		a.scheduleEmit()
		writeJSON(w, http.StatusOK, map[string]any{"ok": true, "tiled": n})
	case "reset_stats":
		a.mgr.ResetStats(req.IDs)
		a.store.AppendLog("QLTK", "INFO", "Đã đặt lại thống kê SM về 0.")
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	case "shutdown":
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
		go func() {
			a.mgr.StopAccounts(nil)
			launcher.RequestTrayQuit()
		}()
	default:
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Hành động không hỗ trợ"})
	}
}

func (a *App) handleCaptureCoords(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var req struct {
		Role        string `json:"role"`
		AccountID   string `json:"account_id"`
		SyncMapZone bool   `json:"sync_map_zone"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Yêu cầu không hợp lệ"})
		return
	}
	role := model.NormalizeRole(req.Role)
	mapID, zoneID, x, y, src, ok := a.mgr.CaptureCoords(role, req.AccountID)
	if !ok {
		roleLabel := "Acc Giảm SM"
		if role == model.RoleKep {
			roleLabel = "Acc Kẹp"
		}
		writeJSON(w, http.StatusBadRequest, map[string]any{
			"error": fmt.Sprintf("Chưa có %s nào đang trong game để lấy tọa độ.", roleLabel),
		})
		return
	}
	cfg := a.store.GetSettings()
	if role == model.RoleKep {
		cfg.KepX, cfg.KepY = x, y
	} else {
		cfg.VictimX, cfg.VictimY = x, y
	}
	if req.SyncMapZone && model.IsKnownMap(mapID) && zoneID >= 0 {
		cfg.TargetMap = mapID
		cfg.TargetZone = zoneID
	}
	if err := a.store.SaveSettings(cfg); err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]any{"error": err.Error()})
		return
	}
	a.mgr.SyncAllConfigs()
	roleTag := "Giảm SM"
	if role == model.RoleKep {
		roleTag = "Acc Kẹp"
	}
	a.store.AppendLog("TỌA ĐỘ", "INFO", fmt.Sprintf("Đã lấy tọa độ %s từ %s: M%d K%d (%d, %d).", roleTag, src, mapID, zoneID, x, y))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{
		"ok":       true,
		"role":     role,
		"source":   src,
		"map_id":   mapID,
		"zone_id":  zoneID,
		"x":        x,
		"y":        y,
		"settings": a.store.GetSettings(),
	})
}

func (a *App) handleSettings(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodGet {
		writeJSON(w, http.StatusOK, a.store.GetSettings())
		return
	}
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	oldCfg := a.store.GetSettings()
	cfg := oldCfg
	if err := json.NewDecoder(r.Body).Decode(&cfg); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Cài đặt không hợp lệ"})
		return
	}
	if err := a.store.SaveSettings(cfg); err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]any{"error": err.Error()})
		return
	}
	saved := a.store.GetSettings()
	a.mgr.SyncAllConfigs()
	a.mgr.RetryPendingCaptchas()
	if saved.PrivacyMode != oldCfg.PrivacyMode {
		a.mgr.RefreshWindowTitles()
	}
	if saved.WindowWidth != oldCfg.WindowWidth || saved.WindowHeight != oldCfg.WindowHeight {
		// Chờ client áp dụng kích thước mới (~450ms) rồi đo khung thật và xếp lưới
		go func() {
			time.Sleep(450 * time.Millisecond)
			a.mgr.TileWindows()
		}()
	}
	a.store.AppendLog("QLTK", "INFO", "Đã lưu cài đặt và đồng bộ tới các client đang chạy.")
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, saved)
}

func (a *App) handleAssignProxies(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Lines []string `json:"lines"`
		IDs   []string `json:"ids"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Danh sách proxy không hợp lệ"})
		return
	}
	assigned, invalid := a.store.AssignProxiesRoundRobin(req.Lines, req.IDs...)
	a.store.AppendLog("PROXY", "INFO", fmt.Sprintf("Đã gán xoay vòng proxy cho %d tài khoản (bỏ qua %d dòng sai).", assigned, invalid))
	a.scheduleEmit()
	writeJSON(w, http.StatusOK, map[string]any{"assigned": assigned, "invalid": invalid})
}

func writeJSON(w http.ResponseWriter, code int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(v)
}

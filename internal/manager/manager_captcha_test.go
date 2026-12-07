package manager

import (
	"bufio"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/store"
)

func TestSwarmStopCallbackDoesNotClobberVisibleTab(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(filepath.Join(dir, "data"))
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, err := st.AddAccount(model.Account{
		Username: "u1",
		Password: "p1",
		ServerID: "sv1",
		Role:     model.RoleVictim,
	})
	if err != nil {
		t.Fatalf("AddAccount: %v", err)
	}
	mgr := New(st, Hooks{})
	mgr.InjectRuntimeForTest(model.AccountRuntime{
		AccountID:        acc.ID,
		PID:              99999,
		HWND:             12345,
		RunMode:          "visible",
		InGame:           true,
		Connected:        true,
		UserRequestedRun: true,
		StatusCode:       "VICTIM_STAND",
	})

	// Stale swarm exit callback must be ignored for visible .NET 10 tab
	mgr.onSwarmAccountExit(acc.ID, "stopped")

	snaps := mgr.SnapshotRuntimes()
	rt := snaps[acc.ID]
	if rt.PID != 99999 || !rt.InGame || rt.StatusCode != "VICTIM_STAND" {
		t.Fatalf("stale swarm callback clobbered visible runtime: %+v", rt)
	}
}

func TestPendingCaptchaRetriesAfterKeySaved(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(filepath.Join(dir, "data"))
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, err := st.AddAccount(model.Account{
		Username: "capuser",
		Password: "p1",
		ServerID: "sv1",
		Role:     model.RoleVictim,
	})
	if err != nil {
		t.Fatalf("AddAccount: %v", err)
	}

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-API-Key") != "valid-key" {
			w.WriteHeader(http.StatusUnauthorized)
			_, _ = w.Write([]byte(`{"ok":false,"error":"bad key"}`))
			return
		}
		_, _ = w.Write([]byte(`{"ok":true,"captcha":"AB12C"}`))
	}))
	defer srv.Close()

	cfg := st.GetSettings()
	cfg.AutoCaptchaEnabled = true
	cfg.CaptchaAPIURL = srv.URL
	cfg.CaptchaAPIKey = ""
	if err := st.SaveSettings(cfg); err != nil {
		t.Fatalf("SaveSettings: %v", err)
	}

	mgr := New(st, Hooks{})
	port, err := mgr.Start(0)
	if err != nil {
		t.Fatalf("Start: %v", err)
	}
	defer mgr.Stop()

	conn, err := net.DialTimeout("tcp", "127.0.0.1:"+itoaPort(port), 2*time.Second)
	if err != nil {
		t.Fatalf("dial hub: %v", err)
	}
	defer conn.Close()
	_, _ = conn.Write([]byte(`{"type":"hello","account_id":"` + acc.ID + `","username":"capuser","role":"victim","pid":123}` + "\n"))

	// Wait for hub registration
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) && !mgr.hub.IsConnected(acc.ID) {
		time.Sleep(20 * time.Millisecond)
	}
	if !mgr.hub.IsConnected(acc.ID) {
		t.Fatal("client did not connect to hub")
	}

	// Send captcha while key is invalid -> fails but stays cached in pending
	mgr.onCaptchaSolve(acc.ID, "req1", "iVBORw0KGgo=", "hint")
	time.Sleep(250 * time.Millisecond)

	// Save valid key and trigger RetryPendingCaptchas
	cfg = st.GetSettings()
	cfg.CaptchaAPIKey = "valid-key"
	_ = st.SaveSettings(cfg)
	mgr.RetryPendingCaptchas()

	_ = conn.SetReadDeadline(time.Now().Add(3 * time.Second))
	sc := bufio.NewScanner(conn)
	gotAnswer := false
	for sc.Scan() {
		var m map[string]any
		if json.Unmarshal(sc.Bytes(), &m) == nil && m["cmd"] == "captcha_answer" {
			if ans, _ := m["answer"].(string); strings.EqualFold(ans, "AB12C") {
				gotAnswer = true
				break
			}
		}
	}
	if !gotAnswer {
		t.Fatal("expected pending captcha to auto-retry and deliver answer AB12C")
	}
}

func itoaPort(p int) string {
	b, _ := json.Marshal(p)
	return string(b)
}

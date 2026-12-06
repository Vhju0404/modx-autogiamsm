package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"auto-giam-sm/internal/hub"
	"auto-giam-sm/internal/launcher"
	"auto-giam-sm/internal/manager"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/store"
)

func TestVaultRoundTripAndRedaction(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(dir)
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, err := st.AddAccount(model.Account{
		Username: "acc_kep_01",
		Password: "SuperSecret#2026",
		ServerID: "sv7",
		Role:     model.RoleKep,
	})
	if err != nil {
		t.Fatalf("AddAccount: %v", err)
	}
	entry := st.AppendLog("TEST", "INFO", "secret=SuperSecret#2026")
	if strings.Contains(entry.Message, "SuperSecret#2026") {
		t.Fatalf("password leaked into log: %s", entry.Message)
	}

	st2, err := store.New(dir)
	if err != nil {
		t.Fatalf("reload store: %v", err)
	}
	got, ok := st2.FindAccount(acc.ID)
	if !ok {
		t.Fatalf("account missing after vault reload")
	}
	if got.Password != "SuperSecret#2026" || !got.IsKep() {
		t.Fatalf("vault mismatch: %+v", got)
	}
}

func TestBuildLaunchPayloadStdinOnly(t *testing.T) {
	acc := model.Account{
		ID:       "id01",
		Username: "kep_user",
		Password: "Secret#999",
		ServerID: "sv2",
		Role:     model.RoleKep,
		UseProxy: true,
		Proxy:    "1.2.3.4:8080:u:p",
	}
	cfg := model.DefaultSettings()
	cfg.TargetMap = 98
	cfg.TargetZone = 12
	cfg.KepX, cfg.KepY = 320, 288
	cfg.GameSpeed = 2.5
	cfg.BlackScreenMode = true

	payload := launcher.BuildLaunchPayload(acc, cfg, 20311, true)
	if payload["ecoMode"] != "blackout" || payload["ipcPort"] != 20311 {
		t.Fatalf("unexpected core payload: %+v", payload)
	}
	if payload["proxy"] != "http://u:p@1.2.3.4:8080" {
		t.Fatalf("unexpected proxy uri: %v", payload["proxy"])
	}
	extra, ok := payload["extra"].(map[string]string)
	if !ok || extra["customIpc"] != "1" || extra["role"] != "kep" || extra["targetMap"] != "98" || extra["targetZone"] != "12" || extra["gameSpeed"] != "2.5" {
		t.Fatalf("unexpected extra map: %+v", payload["extra"])
	}
}

func TestRoundRobinReviveSchedulerAndIpc(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(dir)
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := model.DefaultSettings()
	cfg.TargetMap = 92
	cfg.TargetZone = 7
	_ = st.SaveSettings(cfg)

	k1, _ := st.AddAccount(model.Account{Username: "kep1", Password: "Pw1", ServerID: "sv7", Role: model.RoleKep})
	k2, _ := st.AddAccount(model.Account{Username: "kep2", Password: "Pw2", ServerID: "sv7", Role: model.RoleKep})
	k3, _ := st.AddAccount(model.Account{Username: "kep3", Password: "Pw3", ServerID: "sv7", Role: model.RoleKep})
	vic, _ := st.AddAccount(model.Account{Username: "vic1", Password: "PwV", ServerID: "sv7", Role: model.RoleVictim})

	mgr := manager.New(st, manager.Hooks{})
	port, err := mgr.Start(0)
	if err != nil {
		t.Fatalf("mgr.Start: %v", err)
	}
	defer mgr.Stop()

	// IPC auth_init handshake
	conn, err := net.Dial("tcp", "127.0.0.1:"+itoa(port))
	if err != nil {
		t.Fatalf("dial ipc: %v", err)
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(4 * time.Second))
	rd := bufio.NewReader(conn)
	_, _ = conn.Write([]byte(`{"type":"hello","account_id":"` + vic.ID + `","username":"vic1","pid":1234}` + "\n"))
	sawAuth := false
	for i := 0; i < 4; i++ {
		line, err := rd.ReadString('\n')
		if err != nil {
			t.Fatalf("read cmd %d: %v", i, err)
		}
		if strings.Contains(line, `"cmd":"auth_init"`) && strings.Contains(line, `"PwV"`) {
			sawAuth = true
		}
	}
	if !sawAuth {
		t.Fatalf("did not receive auth_init on hello")
	}

	// Inject 3 ready Namek Keps + 1 dead Victim in M92 K7
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: k1.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 101, HealReady: true, PosX: 200, PosY: 300})
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: k2.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 102, HealReady: true, PosX: 200, PosY: 300})
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: k3.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 103, HealReady: true, PosX: 200, PosY: 300})
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: vic.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 999, IsDead: true, PosX: 600, PosY: 300})

	t0 := time.Now()
	p1 := mgr.EvaluateParty("sv7", t0)
	if p1.ReviveAssigneeID != k1.ID || p1.AnchorCharID != 101 || p1.VictimCharID != 999 || !p1.VictimDead {
		t.Fatalf("turn 1 expected %s, got %+v", k1.ID, p1)
	}
	// Within 2.5s window, keeps same reviver so others don't double-cast
	p1Hold := mgr.EvaluateParty("sv7", t0.Add(1*time.Second))
	if p1Hold.ReviveAssigneeID != k1.ID {
		t.Fatalf("turn 1 hold expected %s, got %s", k1.ID, p1Hold.ReviveAssigneeID)
	}
	// After timeout (>2.5s) or after k1 goes on cooldown -> rotates to k2
	p2 := mgr.EvaluateParty("sv7", t0.Add(3*time.Second))
	if p2.ReviveAssigneeID != k2.ID {
		t.Fatalf("turn 2 expected %s, got %s", k2.ID, p2.ReviveAssigneeID)
	}
	// Victim revives -> clears active turn; dies again -> rotates to k3
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: vic.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 999, IsDead: false, PosX: 600, PosY: 300})
	pAlive := mgr.EvaluateParty("sv7", t0.Add(4*time.Second))
	if pAlive.ReviveAssigneeID != "" {
		t.Fatalf("alive victim should have empty assignee, got %s", pAlive.ReviveAssigneeID)
	}
	mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: vic.ID, InGame: true, AutoEnabled: true, MapID: 92, ZoneID: 7, CharID: 999, IsDead: true, PosX: 600, PosY: 300})
	p3 := mgr.EvaluateParty("sv7", t0.Add(5*time.Second))
	if p3.ReviveAssigneeID != k3.ID {
		t.Fatalf("turn 3 expected %s, got %s", k3.ID, p3.ReviveAssigneeID)
	}
	_ = hub.TelemetryMsg{}
}

func TestHTTPBootstrapFaviconAndCaptureCoords(t *testing.T) {
	app := NewApp()
	if err := app.Startup(t.TempDir(), 0); err != nil {
		t.Fatalf("Startup: %v", err)
	}
	defer app.Shutdown()

	k1, _ := app.store.AddAccount(model.Account{Username: "kep1", Password: "Pw1", ServerID: "sv7", Role: model.RoleKep})
	app.mgr.InjectRuntimeForTest(model.AccountRuntime{AccountID: k1.ID, InGame: true, MapID: 98, ZoneID: 9, PosX: 410, PosY: 288})

	h := app.buildHTTPHandler(frontendAssets)

	// Bootstrap check
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, httptest.NewRequest(http.MethodGet, "/api/bootstrap", nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("bootstrap status %d", rec.Code)
	}
	var boot BootstrapResp
	if err := json.Unmarshal(rec.Body.Bytes(), &boot); err != nil {
		t.Fatalf("decode bootstrap: %v", err)
	}
	if len(boot.Servers) != 21 || len(boot.Maps) != 10 {
		t.Fatalf("unexpected catalog counts: sv=%d maps=%d", len(boot.Servers), len(boot.Maps))
	}

	// Custom Server CRUD check
	svBody := bytes.NewBufferString(`{"id":"custom1","name":"Server Test","host":"127.0.0.1","port":14445}`)
	recSv := httptest.NewRecorder()
	h.ServeHTTP(recSv, httptest.NewRequest(http.MethodPost, "/api/servers", svBody))
	if recSv.Code != http.StatusOK {
		t.Fatalf("upsert server failed: %d %s", recSv.Code, recSv.Body.String())
	}
	if len(app.store.ListServers()) != 22 {
		t.Fatalf("expected 22 servers after upsert, got %d", len(app.store.ListServers()))
	}
	recDelSv := httptest.NewRecorder()
	h.ServeHTTP(recDelSv, httptest.NewRequest(http.MethodDelete, "/api/servers?id=custom1", nil))
	if recDelSv.Code != http.StatusOK || len(app.store.ListServers()) != 21 {
		t.Fatalf("delete server failed: code=%d count=%d", recDelSv.Code, len(app.store.ListServers()))
	}

	// Favicon check
	recFav := httptest.NewRecorder()
	h.ServeHTTP(recFav, httptest.NewRequest(http.MethodGet, "/favicon.ico", nil))
	if recFav.Code != http.StatusOK || recFav.Body.Len() == 0 {
		t.Fatalf("favicon failed: code=%d len=%d", recFav.Code, recFav.Body.Len())
	}

	// Capture coords for Acc Kẹp
	body := bytes.NewBufferString(`{"role":"kep","sync_map_zone":true}`)
	recCap := httptest.NewRecorder()
	h.ServeHTTP(recCap, httptest.NewRequest(http.MethodPost, "/api/coords/capture", body))
	if recCap.Code != http.StatusOK {
		t.Fatalf("capture coords failed: %d %s", recCap.Code, recCap.Body.String())
	}
	cfg := app.store.GetSettings()
	if cfg.KepX != 410 || cfg.KepY != 288 || cfg.TargetMap != 98 || cfg.TargetZone != 9 {
		t.Fatalf("captured settings mismatch: %+v", cfg)
	}

	// Changing TargetMap must reset old map coordinates so client never teleports into walls
	cfg.TargetMap = 100
	cfg.VictimMode = model.VictimModeHomeTele
	if err := app.store.SaveSettings(cfg); err != nil {
		t.Fatalf("SaveSettings map change: %v", err)
	}
	after := app.store.GetSettings()
	if after.KepX != 0 || after.KepY != 0 || after.VictimMode != model.VictimModeHomeTele {
		t.Fatalf("expected coords reset on map change, got %+v", after)
	}
}

func itoa(n int) string {
	b, _ := json.Marshal(n)
	return string(b)
}

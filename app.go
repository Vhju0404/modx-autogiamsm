package main

import (
	"encoding/json"
	"sync"
	"time"

	"auto-giam-sm/internal/manager"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/store"
)

const sseThrottle = 300 * time.Millisecond

type BootstrapResp struct {
	HTTPPort          int                             `json:"http_port"`
	TCPPort           int                             `json:"tcp_port"`
	Accounts          []model.AccountView             `json:"accounts"`
	Servers           []model.ServerEntry             `json:"servers"`
	Maps              []model.MapEntry                `json:"maps"`
	Settings          model.AppSettings               `json:"settings"`
	Runtimes          map[string]model.AccountRuntime `json:"runtimes"`
	Logs              []model.LogEntry                `json:"logs"`
	MaintenanceActive bool                            `json:"maintenance_active"`
	MaintenanceReason string                          `json:"maintenance_reason"`
}

type SnapshotResp struct {
	Accounts          []model.AccountView             `json:"accounts"`
	Servers           []model.ServerEntry             `json:"servers"`
	Runtimes          map[string]model.AccountRuntime `json:"runtimes"`
	Logs              []model.LogEntry                `json:"logs"`
	Settings          model.AppSettings               `json:"settings"`
	MaintenanceActive bool                            `json:"maintenance_active"`
	MaintenanceReason string                          `json:"maintenance_reason"`
}

type App struct {
	store    *store.Store
	mgr      *manager.Manager
	httpPort int
	tcpPort  int

	sseMu      sync.Mutex
	sseClients map[chan []byte]struct{}
	closed     bool

	emitMu    sync.Mutex
	emitTimer *time.Timer
	emitDirty bool
}

func NewApp() *App {
	return &App{
		sseClients: make(map[chan []byte]struct{}),
	}
}

func (a *App) Startup(dataDir string, tcpPortOverride int) error {
	st, err := store.New(dataDir)
	if err != nil {
		return err
	}
	mgr := manager.New(st, manager.Hooks{
		OnStateChanged: a.scheduleEmit,
	})
	boundTCP, err := mgr.Start(tcpPortOverride)
	if err != nil {
		return err
	}
	a.store = st
	a.mgr = mgr
	a.tcpPort = boundTCP
	return nil
}

func (a *App) Shutdown() {
	a.emitMu.Lock()
	if a.emitTimer != nil {
		a.emitTimer.Stop()
		a.emitTimer = nil
	}
	a.emitMu.Unlock()

	a.sseMu.Lock()
	a.closed = true
	for ch := range a.sseClients {
		close(ch)
		delete(a.sseClients, ch)
	}
	a.sseMu.Unlock()

	if a.mgr != nil {
		a.mgr.Stop()
	}
}

func (a *App) Bootstrap() BootstrapResp {
	mAct, mReason := a.mgr.GetMaintenanceStatus()
	return BootstrapResp{
		HTTPPort:          a.httpPort,
		TCPPort:           a.tcpPort,
		Accounts:          a.store.ListAccountViews(),
		Servers:           a.store.ListServers(),
		Maps:              model.SelectableMaps,
		Settings:          a.store.GetSettings(),
		Runtimes:          a.mgr.SnapshotRuntimes(),
		Logs:              a.store.TailLogs(60),
		MaintenanceActive: mAct,
		MaintenanceReason: mReason,
	}
}

func (a *App) Snapshot() SnapshotResp {
	mAct, mReason := a.mgr.GetMaintenanceStatus()
	return SnapshotResp{
		Accounts:          a.store.ListAccountViews(),
		Servers:           a.store.ListServers(),
		Runtimes:          a.mgr.SnapshotRuntimes(),
		Logs:              a.store.TailLogs(60),
		Settings:          a.store.GetSettings(),
		MaintenanceActive: mAct,
		MaintenanceReason: mReason,
	}
}

func (a *App) addSSEClient() chan []byte {
	ch := make(chan []byte, 4)
	a.sseMu.Lock()
	if !a.closed {
		a.sseClients[ch] = struct{}{}
	} else {
		close(ch)
	}
	a.sseMu.Unlock()
	return ch
}

func (a *App) removeSSEClient(ch chan []byte) {
	a.sseMu.Lock()
	if _, ok := a.sseClients[ch]; ok {
		delete(a.sseClients, ch)
		close(ch)
	}
	a.sseMu.Unlock()
}

func (a *App) scheduleEmit() {
	a.emitMu.Lock()
	defer a.emitMu.Unlock()
	a.emitDirty = true
	if a.emitTimer != nil {
		return
	}
	a.emitTimer = time.AfterFunc(sseThrottle, func() {
		a.emitMu.Lock()
		a.emitTimer = nil
		dirty := a.emitDirty
		a.emitDirty = false
		a.emitMu.Unlock()
		if dirty {
			a.broadcastSnapshot()
		}
	})
}

func (a *App) broadcastSnapshot() {
	payload, err := json.Marshal(a.Snapshot())
	if err != nil {
		return
	}
	a.sseMu.Lock()
	defer a.sseMu.Unlock()
	for ch := range a.sseClients {
		select {
		case ch <- payload:
		default:
			// drop oldest if slow browser tab
			select {
			case <-ch:
			default:
			}
			select {
			case ch <- payload:
			default:
			}
		}
	}
}

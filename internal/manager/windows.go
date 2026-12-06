package manager

import (
	"auto-giam-sm/internal/launcher"
)

func (m *Manager) SetWindowVisibility(ids []string, visible bool) int {
	targets := m.resolveTargets(ids)
	changed := 0
	for _, acc := range targets {
		m.mu.Lock()
		rt := m.ensureRuntimeLocked(acc.ID)
		isSwarm := rt.RunMode == "headless" || m.isSwarmPID(rt.PID)
		if isSwarm {
			m.mu.Unlock()
			continue
		}
		rt.WindowVisible = visible
		hwnd := rt.HWND
		pid := rt.PID
		m.mu.Unlock()

		if hwnd == 0 && pid > 0 {
			hwnd = launcher.FindAnyMainWindowByPID(pid)
		}
		if hwnd != 0 {
			if visible {
				if launcher.ShowWindow(hwnd) {
					changed++
				}
			} else {
				if launcher.HideWindow(hwnd) {
					launcher.EmptyWorkingSet(pid)
					changed++
				}
			}
			m.mu.Lock()
			if r := m.runtimes[acc.ID]; r != nil {
				r.HWND = hwnd
				r.WindowVisible = launcher.IsWindowVisible(hwnd)
			}
			m.mu.Unlock()
		}
	}
	m.emit()
	return changed
}

func (m *Manager) TileWindows() int {
	cfg := m.store.GetSettings()
	var hwnds []uintptr
	for _, acc := range m.store.ListAccounts() {
		m.mu.RLock()
		rt := m.runtimes[acc.ID]
		var pid uint32
		var hwnd uintptr
		if rt != nil && rt.RunMode != "headless" && !m.isSwarmPID(rt.PID) {
			pid = rt.PID
			hwnd = rt.HWND
		}
		m.mu.RUnlock()
		if hwnd == 0 && pid > 0 {
			hwnd = launcher.FindAnyMainWindowByPID(pid)
		}
		if hwnd != 0 {
			hwnds = append(hwnds, hwnd)
		}
	}
	return launcher.ArrangeGrid(hwnds, cfg.WindowWidth, cfg.WindowHeight)
}

func (m *Manager) RefreshWindowTitles() {
	cfg := m.store.GetSettings()
	for _, acc := range m.store.ListAccounts() {
		m.mu.RLock()
		rt := m.runtimes[acc.ID]
		var pid uint32
		var hwnd uintptr
		if rt != nil && rt.RunMode != "headless" && !m.isSwarmPID(rt.PID) {
			pid = rt.PID
			hwnd = rt.HWND
		}
		m.mu.RUnlock()
		if hwnd == 0 && pid > 0 {
			hwnd = launcher.FindAnyMainWindowByPID(pid)
		}
		if hwnd != 0 {
			launcher.SetWindowTitle(hwnd, launcher.FormatWindowTitle(acc, cfg.PrivacyMode))
		}
	}
}

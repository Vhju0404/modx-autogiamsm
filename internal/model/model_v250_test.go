package model

import "testing"

func TestDefaultSettingsCleanV250Path(t *testing.T) {
	cfg := DefaultSettings()
	if cfg.GameExePath != `game\NroClient250.exe` {
		t.Fatalf("expected default game\\NroClient250.exe, got %q", cfg.GameExePath)
	}
	cfg.GameExePath = `game\legacy_client.exe`
	cfg.Normalize()
	if cfg.GameExePath != `game\NroClient250.exe` {
		t.Fatalf("expected legacy exe migrated to game\\NroClient250.exe, got %q", cfg.GameExePath)
	}
}

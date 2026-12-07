package manager_test

import (
	"testing"
	"time"

	"auto-giam-sm/internal/manager"
	"auto-giam-sm/internal/model"
	"auto-giam-sm/internal/store"
)

func TestPartySyncPetReviveAndAnchorReady(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.TargetMap = 100
	cfg.TargetZone = 5
	cfg.VictimMode = model.VictimModeKepRevive
	cfg.ReviveTarget = model.ReviveTargetPet
	if err := st.SaveSettings(cfg); err != nil {
		t.Fatalf("SaveSettings: %v", err)
	}

	kep, _ := st.AddAccount(model.Account{Username: "kep1", Password: "p", ServerID: "sv7", Role: model.RoleKep})
	vic, _ := st.AddAccount(model.Account{Username: "vic1", Password: "p", ServerID: "sv7", Role: model.RoleVictim})

	mgr := manager.New(st, manager.Hooks{})
	mgr.InjectRuntimeForTest(model.AccountRuntime{
		AccountID:        kep.ID,
		AutoEnabled:      true,
		UserRequestedRun: true,
		Connected:        true,
		InGame:           true,
		CharID:           1001,
		MapID:            100,
		ZoneID:           5,
		HealReady:        true,
		SpotReady:        true,
	})
	mgr.InjectRuntimeForTest(model.AccountRuntime{
		AccountID:        vic.ID,
		AutoEnabled:      true,
		UserRequestedRun: true,
		Connected:        true,
		InGame:           true,
		CharID:           2002,
		MapID:            100,
		ZoneID:           5,
		IsDead:           false,
		PetDead:          true,
		PetPower:         50_000_000,
	})

	p := mgr.EvaluateParty("sv7", time.Now())
	if !p.HasActiveKep || !p.AnchorReady || p.AnchorCharID != 1001 {
		t.Fatalf("expected HasActiveKep & AnchorReady for char 1001, got %+v", p)
	}
	if !p.VictimPetDead || p.ReviveTarget != model.ReviveTargetPet {
		t.Fatalf("expected VictimPetDead & ReviveTarget=pet, got %+v", p)
	}
	if p.ReviveAssigneeID != kep.ID {
		t.Fatalf("expected Namek reviver assigned for dead pet, got %q", p.ReviveAssigneeID)
	}
}

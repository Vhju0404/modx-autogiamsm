# Spec: Auto Giam SM v2.5.0 (Clean-Room Hybrid Multi-Session)

## 1. Goal & Provenance
- **Target:** `auto-giam-sm` (`AutoGiamSM.exe`, UI `:20312`, Hub `:20311`, repo `Vhju0404/modx-autogiamsm` public).
- **Architecture:** Clean-room 3-tier hybrid (Go QLTK + Rust Tokio IOCP `game\nro-swarm.exe` + `.NET 10` Win32 `game\NroClient250.exe`) with 2-mode Run Picker Modal (`[1] 👁 Chạy hiện tab` / `[2] 👻 Chạy ẩn tab`) and legacy WinForms/Unity folders removed completely.

## 2. IPC & Party Coordination Contract (1:1 with `internal/hub/hub.go` & `internal/manager/party.go`)
- **Client/Swarm -> Go:** `hello` (`account_id`, `username`, `role`, `pid`), `telemetry` (`char_id`, `char_name`, `pos_x`, `pos_y`, `in_game`, `is_dead`, `heal_ready`, `heal_cd_ms`, `auto_enabled`, `state`, `status_code`, `status`, `map_id`, `map_name`, `zone_id`, `other_players`, `c_flag`, `hp`, `hp_max`, `mp`, `mp_max`, `damage`, `defense`, `crit`, `potential`, `has_yardat`, `wearing_yardat`, `game_speed`, `current_power`, `initial_power`, `reduced_power`, `last_drop`, `death_count`, `drop_per_min`, `target_power`), `log`, `captcha_solve`, `server_maint`.
- **Go -> Client/Swarm:** `auth_init`, `set_auto`, `reset_stats`, `go_map`, `update_config` (all 29 runtime knobs), `sync_party` (anchor + `kep_char_ids` + `ready_kep_count` + victim state + `revive_assignee_id` round-robin + ally lists), `captcha_answer`, `quit`.

## 3. Core Automation Modes & Safety
- **Role `kep` (14 Namek Round-Robin Healer / Yardat Anchor):**
  - P1: Dead -> `returnTownFromDead()` -> pick chicken leg (`tid 74`) at home -> goback; auto eat bean (HP/MP <= 25%) + ask clan bean (`clanMessage(1, "", -1)` every 5m if beans <= 2).
  - P1.5: `BossDodgeEnabled` -> detect Boss (`charId < 0 && cTypePk == 5`) or hostile PK (`cTypePk == 3 || cFlag == 8 || diff flag`, ignoring allies) -> hop to `destZone + 1` (or 13 if 14) for 40s.
  - P2: Travel to `TargetMap` (default 92) & `TargetZone` (default 5) via Yardat (`gotoPlayer(anchorCharId)`) if enabled, else `MapRouter` / Rust `Navigator` (with Future Calick NPC 38 `27/28/29 -> 102 -> 92..103` + `cmd -105` `transportNow()` / `-65` ship skip).
  - P3: In `kep_revive` mode, track Namek Heal skill (`id 7`) readiness/CD; when victim dead in zone AND (`revive_assignee_id == account_id` OR standalone fallback 4s), move within range and cast Heal `sendPlayerAttack([], [victim], -1)` (`cmd -60`).
  - P4–P5: Return to `(KepX, KepY)` with 3-fail wall backoff (25s), Anti-AFK (`wiggle` ±8px/12s or `jump` -36px/10s).
- **Role `victim` (Acc Giảm SM):**
  - P0: `TargetPower > 0 && currentPower <= TargetPower` -> stop auto, emit `TARGET_REACHED`.
  - P1 (in target map & zone): auto-friend anchors if `VictimUseYardat`; when dead: in `home_tele` (Chùa Yardat 1 HP) immediately `returnTownFromDead()` (NEVER pick chicken leg at home!), in `kep_revive` wait for assigned Namek (fallback return home after `VictimFallbackHomeSec` if `ReadyKepCount == 0`); when alive: pick dropped gold (`76/188/189/190` or `type==9`), hold `(VictimX, VictimY)` or hug nearest alive mob (`VictimHugMobIfIdle`, NEVER attack mobs).
  - P2 (outside target map/zone): Yardat `gotoPlayer` to any friended anchor in target zone, else navigate to `TargetMap` + `requestChangeZone(TargetZone)`.

## 4. Verification Gates
- **T1:** `.NET 10` `NroClient250.exe --selftest` (`PowerDropSelfTest`), Rust `cargo test` (Future graph + Round-robin + Yardat 1HP + PowerTracker), Go `go test -count=1 ./...`, `node --check`.
- **T2:** 6-gate source + 3-EXE binary scan (`0` hits), clean ZIP (`SENSITIVE=0`), orphan push to `Vhju0404/modx-autogiamsm` (switched public) + Release `v2.5.0`.
- **T3:** Live TeaMobi smoke test (`nro-swarm.exe --daemon`) proving real login/map/telemetry over proxy (read-only: `auto_enabled=false`, 0 movement/death/spend).

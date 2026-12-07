use std::sync::Arc;

use crate::bot::profile::{FarmProfile, PartySync};
use crate::bot::spot_pet::{self, YardatGotoHelper};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::{classify_maintenance, fold_vi, MaintenanceKind};
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::{teleport_to, Navigator};

#[derive(Debug, Clone)]
pub enum BotEvent {
    Log(&'static str, String),
    ServerMaint(String),
}

pub struct BotFsm {
    pub account_id: String,
    pub profile: FarmProfile,
    pub party: PartySync,
    pub override_map_id: Option<u16>,
    pub override_zone_mode: String,
    pub override_zone_id: i8,
    pub manual_go_map: Option<u16>,
    pub paused: bool,

    pub state_name: String,
    pub status_code: String,
    pub status_text: String,

    pub initial_power: i64,
    pub current_power: i64,
    pub reduced_power: i64,
    pub last_drop: i64,
    pub death_count: i32,
    pub session_start_ms: i64,
    pub heal_ready: bool,
    pub heal_cd_ms: i32,
    pub spot_ready: bool,
    pub pet_dead: bool,
    pub pet_hp: i64,
    pub pet_power: i64,

    nav: Navigator,
    was_dead: bool,
    last_dead_req_ms: i64,
    last_bean_ms: i64,
    last_ask_clan_ms: i64,
    last_zone_ms: i64,
    last_move_ms: i64,
    last_cast_ms: i64,
    last_pick_ms: i64,
    last_hug_ms: i64,
    last_anti_afk_ms: i64,
    wiggle_toggle: bool,
    victim_dead_since_ms: i64,
    dead_in_zone_since_ms: i64,
    alive_no_hit_since_ms: i64,
    last_alive_hp: i64,
    boss_dodge_until_ms: i64,
    boss_dodge_threat: String,
    yardat: YardatGotoHelper,
    inv_equip_attempts: u8,
    last_equip_inv_ms: i64,
    last_pet_status_ms: i64,
    last_pet_info_ms: i64,
    prev_pet_dead: bool,
}

impl BotFsm {
    pub fn new(profile: FarmProfile) -> Self {
        Self {
            account_id: String::new(),
            paused: !profile.auto_enabled,
            profile,
            party: PartySync::default(),
            override_map_id: None,
            override_zone_mode: String::new(),
            override_zone_id: 0,
            manual_go_map: None,
            state_name: "Connecting".to_string(),
            status_code: "CONNECTING".to_string(),
            status_text: "Đang đăng nhập...".to_string(),
            initial_power: 0,
            current_power: 0,
            reduced_power: 0,
            last_drop: 0,
            death_count: 0,
            session_start_ms: 0,
            heal_ready: false,
            heal_cd_ms: 0,
            spot_ready: false,
            pet_dead: false,
            pet_hp: 0,
            pet_power: 0,
            nav: Navigator::default(),
            was_dead: false,
            last_dead_req_ms: 0,
            last_bean_ms: 0,
            last_ask_clan_ms: 0,
            last_zone_ms: 0,
            last_move_ms: 0,
            last_cast_ms: 0,
            last_pick_ms: 0,
            last_hug_ms: 0,
            last_anti_afk_ms: 0,
            wiggle_toggle: false,
            victim_dead_since_ms: 0,
            dead_in_zone_since_ms: 0,
            alive_no_hit_since_ms: 0,
            last_alive_hp: -1,
            boss_dodge_until_ms: 0,
            boss_dodge_threat: String::new(),
            yardat: YardatGotoHelper::default(),
            inv_equip_attempts: 0,
            last_equip_inv_ms: 0,
            last_pet_status_ms: 0,
            last_pet_info_ms: 0,
            prev_pet_dead: false,
        }
    }

    pub fn set_state(&mut self, state: &str, code: &str, text: &str) {
        self.state_name = state.to_string();
        self.status_code = code.to_string();
        self.status_text = text.to_string();
    }

    pub fn reset_stats(&mut self, cur_power: i64, now_ms: i64) {
        self.initial_power = cur_power.max(0);
        self.current_power = cur_power.max(0);
        self.reduced_power = 0;
        self.last_drop = 0;
        self.death_count = 0;
        self.session_start_ms = if cur_power > 0 { now_ms } else { 0 };
    }

    pub fn drop_per_min(&self, now_ms: i64) -> i64 {
        if self.reduced_power <= 0 || self.session_start_ms <= 0 || now_ms <= self.session_start_ms {
            return 0;
        }
        let elapsed = (now_ms - self.session_start_ms).max(1000) as f64;
        ((self.reduced_power as f64) * 60_000.0 / elapsed).round() as i64
    }

    pub fn on_reconnect(&mut self) {
        self.nav.cancel();
        self.yardat.on_reconnect();
        self.inv_equip_attempts = 0;
        self.spot_ready = false;
        self.pet_dead = false;
        self.boss_dodge_until_ms = 0;
        self.dead_in_zone_since_ms = 0;
        self.victim_dead_since_ms = 0;
    }

    pub fn on_map_loaded(&mut self, map_id: u16, now_ms: i64) {
        self.nav.on_map_loaded(map_id, now_ms);
        self.yardat.on_map_loaded();
        self.last_zone_ms = 0;
        self.inv_equip_attempts = 0;
        self.spot_ready = false;
        self.dead_in_zone_since_ms = 0;
        self.alive_no_hit_since_ms = 0;
        self.last_alive_hp = -1;
        if self.manual_go_map == Some(map_id) {
            self.manual_go_map = None;
            self.nav.cancel();
        }
    }

    fn observe_power(&mut self, new_power: i64, dead_now: bool, now_ms: i64) {
        if dead_now && !self.was_dead {
            self.death_count += 1;
        }
        self.was_dead = dead_now;
        if new_power <= 0 {
            return;
        }
        if self.initial_power <= 0 {
            self.initial_power = new_power;
            self.current_power = new_power;
            if self.session_start_ms <= 0 {
                self.session_start_ms = now_ms;
            }
            return;
        }
        if new_power < self.current_power {
            let delta = self.current_power - new_power;
            self.last_drop = delta;
            self.reduced_power += delta;
        }
        self.current_power = new_power;
    }

    pub fn has_yardat(st: &SessionState, world: &SharedWorld) -> (bool, bool) {
        spot_pet::has_yardat(st, world)
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        graph: &Arc<MapGraph>,
        world: &Arc<SharedWorld>,
        now_ms: i64,
    ) -> (Vec<Packet>, Vec<BotEvent>) {
        let mut pkts = Vec::new();
        let mut evs = Vec::new();

        // Drain server notices (maintenance + yardat errors)
        let notices: Vec<String> = st.pending_dialog_queue.drain(..).chain(st.pending_info_queue.drain(..)).collect();
        for raw in notices {
            match classify_maintenance(&raw) {
                MaintenanceKind::Imminent | MaintenanceKind::Active => {
                    evs.push(BotEvent::ServerMaint(format!("imminent|{}", raw.trim())));
                    return (pkts, evs);
                }
                _ => {}
            }
            let f = fold_vi(&raw);
            self.yardat.on_notice(&f, now_ms);
        }

        // Handle space ship transport (-105): skip if paid+gems, else wait for arrival before moving.
        if st.transport_pending {
            let allow_paid = if self.profile.is_kep() { self.profile.kep_fast_future } else { self.profile.fast_future };
            if !st.transport_sent && allow_paid && (st.luong + st.luong_khoa) >= 1 {
                st.transport_sent = true;
                pkts.push(tx::transport_now());
            } else if !st.transport_sent && st.transport_ready_at_ms > 0 && now_ms >= st.transport_ready_at_ms {
                st.transport_sent = true;
                pkts.push(tx::transport_now());
            } else if st.transport_expire_at_ms > 0 && now_ms >= st.transport_expire_at_ms {
                st.transport_pending = false;
                st.transport_sent = false;
            }
            if st.transport_pending {
                self.set_state("TravelFuture", "TRAVEL_SHIP", "Đang bay tàu vũ trụ...");
                return (pkts, evs);
            }
        }

        // Auto-accept friend request popup
        if let Some(menu) = st.menu.as_ref() {
            let cf = fold_vi(&menu.chat);
            if cf.contains("ketban") {
                if let Some((idx, _)) = menu.options.iter().enumerate().find(|(_, o)| fold_vi(o).contains("dongy")) {
                    let nid = menu.npc_id;
                    st.menu = None;
                    pkts.push(tx::confirm_menu(nid, idx as i8));
                    return (pkts, evs);
                }
            }
        }

        let is_dead = st.is_die || st.hp <= 0;
        self.observe_power(st.power, is_dead, now_ms);

        if let Some(m) = self.manual_go_map {
            if st.map_id == m {
                self.manual_go_map = None;
                self.nav.cancel();
            } else {
                self.set_state("TravelFuture", "TRAVEL_FUTURE", &format!("Đang đi tới M{}...", m));
                self.nav.goto(m, st.map_id);
                pkts.extend(self.nav.tick(st, graph, world, self.profile.use_capsule, now_ms));
                return (pkts, evs);
            }
        }

        if self.profile.is_kep() {
            self.tick_kep(st, graph, world, is_dead, now_ms, &mut pkts, &mut evs);
        } else {
            self.tick_victim(st, graph, world, is_dead, now_ms, &mut pkts, &mut evs);
        }
        (pkts, evs)
    }

    fn tick_kep(
        &mut self,
        st: &mut SessionState,
        graph: &Arc<MapGraph>,
        world: &Arc<SharedWorld>,
        is_dead: bool,
        now_ms: i64,
        pkts: &mut Vec<Packet>,
        evs: &mut Vec<BotEvent>,
    ) {
        self.heal_ready = false;
        self.heal_cd_ms = 0;
        if self.paused || !self.profile.auto_enabled {
            self.spot_ready = false;
            self.set_state("Idle", "IDLE", "Acc Kẹp (Tạm dừng)");
            return;
        }
        if is_dead {
            self.spot_ready = false;
            if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 1500 {
                self.last_dead_req_ms = now_ms;
                pkts.push(tx::return_town_from_dead());
            }
            self.set_state("ReturningHome", "KEP_RETURN_HOME", "Acc Kẹp: Chết — về nhà hồi phục...");
            return;
        }
        if matches!(st.map_id, 21 | 22 | 23) && (st.hp < st.hp_max || st.mp < st.mp_max) {
            self.spot_ready = false;
            if let Some(im) = st.items.iter().find(|it| it.template_id == 74).cloned() {
                if self.last_pick_ms == 0 || now_ms - self.last_pick_ms >= 500 {
                    self.last_pick_ms = now_ms;
                    if (st.cx - im.x).abs() > 65 || (st.cy - im.y).abs() > 65 {
                        teleport_to(st, im.x, im.y, true, pkts);
                    } else {
                        pkts.push(tx::pick_item(im.item_map_id));
                    }
                }
                self.set_state("ReturningHome", "KEP_HEAL", "Acc Kẹp: Ăn đùi gà hồi phục...");
                return;
            }
        }
        if self.profile.kep_auto_bean && (st.hp_percent() <= 25 || st.mp_percent() <= 25) && (self.last_bean_ms == 0 || now_ms - self.last_bean_ms >= 3500) {
            if let Some(bt) = st.find_bean_template_id(world) {
                self.last_bean_ms = now_ms;
                pkts.push(tx::use_item(0, 1, -1, bt));
            }
        }
        if self.profile.kep_ask_bean && st.has_clan() && st.hp_potion <= 2 && (self.last_ask_clan_ms == 0 || now_ms - self.last_ask_clan_ms >= 300_000) {
            self.last_ask_clan_ms = now_ms;
            pkts.push(tx::clan_message(1, None, -1));
        }

        let dest_map = self.override_map_id.unwrap_or(self.profile.target_map.max(0) as u16);
        let dest_zone = self.profile.target_zone.max(0) as i8;

        // Boss/PK 40s dodge
        if self.profile.boss_dodge && st.map_id == dest_map {
            if st.zone_id == dest_zone {
                if let Some(threat) = self.detect_threat(st) {
                    self.spot_ready = false;
                    self.boss_dodge_until_ms = now_ms + 40_000;
                    self.boss_dodge_threat = threat.clone();
                    let safe_z = spot_pet::pick_dodge_zone(st, dest_zone);
                    if self.last_zone_ms == 0 || now_ms - self.last_zone_ms >= 2200 {
                        self.last_zone_ms = now_ms;
                        pkts.push(tx::request_change_zone(safe_z));
                        evs.push(BotEvent::Log("WARN", format!("Acc Kẹp phát hiện {} → né sang K{} (40s).", threat, safe_z)));
                    }
                    self.set_state("SelectingZone", "BOSS_DODGE", &format!("Acc Kẹp: Né {} sang K{}...", threat, safe_z));
                    return;
                }
            } else if now_ms < self.boss_dodge_until_ms {
                self.spot_ready = false;
                let rem = (self.boss_dodge_until_ms - now_ms + 999) / 1000;
                let th = self.boss_dodge_threat.clone();
                self.set_state("Paused", "BOSS_DODGE", &format!("Acc Kẹp: Né {} ({}s)...", th, rem));
                return;
            }
        }

        if st.map_id != dest_map || st.zone_id != dest_zone {
            self.spot_ready = false;
            if self.profile.kep_use_yardat && self.party.has_anchor_in_target(dest_map as i32, dest_zone as i32) {
                let kep_ids = self.party.kep_char_ids.clone();
                if self.yardat.try_goto_any(st, world, self.party.anchor_char_id, &kep_ids, now_ms, pkts) {
                    self.set_state("TravelFuture", "KEP_YARDAT", &format!("Acc Kẹp: Tele Yardat M{} K{}...", dest_map, dest_zone));
                    return;
                }
            }
            if st.map_id != dest_map {
                self.set_state("TravelFuture", "KEP_TRAVEL", &format!("Acc Kẹp: Goback M{}...", dest_map));
                self.nav.goto(dest_map, st.map_id);
                pkts.extend(self.nav.tick(st, graph, world, self.profile.use_capsule, now_ms));
                return;
            }
            self.nav.cancel();
            if self.last_zone_ms == 0 || now_ms - self.last_zone_ms >= 2200 {
                self.last_zone_ms = now_ms;
                pkts.push(tx::request_change_zone(dest_zone));
            }
            self.set_state("SelectingZone", "KEP_ZONE", &format!("Acc Kẹp: Vào K{}...", dest_zone));
            return;
        }
        self.nav.cancel();

        if self.profile.kep_use_yardat {
            let aid = self.party.anchor_char_id;
            self.yardat.try_send_friend(st.char_id, aid, now_ms, pkts);
        }

        // Auto-equip Invisible outfit (ID 449 / Người Vô Hình) for non-Namek or Yardat anchor mode
        let want_inv = self.profile.kep_use_invisible && (st.gender != 1 || self.profile.is_home_tele());
        let (_, wearing_inv) = spot_pet::has_invisible(st, world);
        if want_inv && !wearing_inv && self.inv_equip_attempts < 3 {
            if let Some(bag_idx) = spot_pet::find_invisible_bag_idx(st, world) {
                if self.last_equip_inv_ms == 0 || now_ms - self.last_equip_inv_ms >= 2500 {
                    self.last_equip_inv_ms = now_ms;
                    self.inv_equip_attempts = self.inv_equip_attempts.saturating_add(1);
                    pkts.push(tx::get_item(4, bag_idx as i8));
                }
                self.set_state("SelectingZone", "KEP_INVISIBLE", "Acc Kẹp: Đang mặc cải trang Vô Hình...");
                return;
            }
        }

        // Namek Heal skill (template_id == 7) resolved via world.meta.skills (real cooldown & mana)
        let heal_meta = spot_pet::resolve_heal_skill(st, world);
        let (has_heal, cd_left, heal_ready, rx, ry) = if let Some(meta) = heal_meta {
            let cd_ms = (meta.cooldown_ms.max(1000) as i64) + 250;
            let last = st.skill_last_use_ms.get(&7).copied().unwrap_or(0);
            let left = if last > 0 && now_ms >= last && now_ms - last < cd_ms {
                (cd_ms - (now_ms - last)) as i32
            } else {
                0
            };
            let req_mp = spot_pet::required_mana(st, &meta);
            let ready = left == 0 && st.mp >= req_mp;
            (true, left, ready, meta.dx.max(60), meta.dy.max(60))
        } else {
            (false, 0, false, 60, 60)
        };
        self.heal_ready = heal_ready;
        self.heal_cd_ms = cd_left;

        let eff_revive_target = if !self.party.revive_target.is_empty() {
            self.party.revive_target.clone()
        } else {
            self.profile.revive_target.clone()
        };

        if has_heal && !self.profile.is_home_tele() {
            let dead_target = spot_pet::find_dead_revive_target(st, &self.party, &eff_revive_target);
            if dead_target.is_some() {
                if self.victim_dead_since_ms == 0 { self.victim_dead_since_ms = now_ms; }
            } else {
                self.victim_dead_since_ms = 0;
            }
            let assigned = self.party.is_assigned_reviver(&self.account_id);
            let fallback = dead_target.is_some() && self.party.revive_assignee_id.is_empty() && now_ms - self.victim_dead_since_ms >= 4000;
            if let Some((v, is_pet)) = dead_target {
                if heal_ready && (assigned || fallback) {
                    if (st.cx - v.x).abs() > rx || (st.cy - v.y).abs() > ry {
                        if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 220 {
                            self.last_move_ms = now_ms;
                            let tx_x = (v.x + if st.cx <= v.x { -24 } else { 24 }).max(24);
                            teleport_to(st, tx_x, v.y, true, pkts);
                        }
                    } else if self.last_cast_ms == 0 || now_ms - self.last_cast_ms >= 800 {
                        self.last_cast_ms = now_ms;
                        st.skill_last_use_ms.insert(7, now_ms);
                        pkts.push(tx::select_skill(7));
                        let dir = if v.x >= st.cx { 1 } else { -1 };
                        pkts.push(tx::attack_char(v.char_id, dir));
                    }
                    let code = if is_pet { "KEP_REVIVING_PET" } else { "KEP_REVIVING" };
                    let label = if is_pet {
                        format!("Acc Kẹp: Hồi sinh Đệ tử ({})...", v.name)
                    } else {
                        format!("Acc Kẹp: Hồi sinh {}...", v.name)
                    };
                    self.set_state("Reviving", code, &label);
                    return;
                }
            }
        }

        // Auto 2-mob midpoint spot OR manual KepX/KepY
        let mut stand_x = st.cx;
        let mut stand_y = st.cy;
        let mut has_spot_target = false;
        let mut used_auto_spot = false;
        if self.profile.auto_mob_spot {
            if let Some((mx, my)) = spot_pet::find_zone_spot(st) {
                stand_x = mx;
                stand_y = my;
                has_spot_target = true;
                used_auto_spot = true;
            }
        } else if self.profile.kep_x > 0 {
            stand_x = self.profile.kep_x as i16;
            stand_y = if self.profile.kep_y > 24 { self.profile.kep_y as i16 } else { st.cy };
            has_spot_target = true;
        }

        if has_spot_target && ((st.cx - stand_x).abs() > 32 || (st.cy - stand_y).abs() > 48) {
            self.spot_ready = false;
            if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 220 {
                self.last_move_ms = now_ms;
                teleport_to(st, stand_x, stand_y, true, pkts);
            }
            if used_auto_spot {
                self.set_state("SelectingZone", "KEP_AUTO_SPOT", &format!("Acc Kẹp: Vào giữa 2 quái ({},{})...", stand_x, stand_y));
            } else {
                self.set_state("SelectingZone", "KEP_MOVE", &format!("Acc Kẹp: Về ({},{})...", stand_x, stand_y));
            }
            return;
        }
        self.spot_ready = true;

        // While wearing Invisible outfit, stay completely still so "Vô hình khi đứng yên" never breaks!
        if !wearing_inv {
            spot_pet::step_kep_afk(
                &self.profile.kep_anti_afk,
                st,
                stand_x,
                stand_y,
                now_ms,
                &mut self.last_anti_afk_ms,
                &mut self.wiggle_toggle,
                pkts,
            );
        }
        let inv_tag = if wearing_inv { " [Vô hình]" } else { "" };
        if self.profile.is_home_tele() {
            self.set_state("Idle", "KEP_STANDBY", &format!("Acc Kẹp: Giữ điểm 2 quái K{}{}", dest_zone, inv_tag));
        } else if !heal_ready && cd_left > 0 {
            self.set_state("Idle", "KEP_COOLDOWN", &format!("Acc Kẹp: CD Trị thương ({}s){}...", (cd_left + 999) / 1000, inv_tag));
        } else {
            self.set_state("Idle", "KEP_STANDBY", &format!("Acc Kẹp: Sẵn sàng hồi sinh (K{}){}", dest_zone, inv_tag));
        }
    }

    fn tick_victim(
        &mut self,
        st: &mut SessionState,
        graph: &Arc<MapGraph>,
        world: &Arc<SharedWorld>,
        is_dead: bool,
        now_ms: i64,
        pkts: &mut Vec<Packet>,
        evs: &mut Vec<BotEvent>,
    ) {
        if self.profile.target_power > 0 && self.current_power > 0 && self.current_power <= self.profile.target_power {
            self.profile.auto_enabled = false;
            self.paused = true;
            self.set_state("TargetReached", "TARGET_REACHED", "Hoàn thành — Đã đạt mốc SM mục tiêu!");
            evs.push(BotEvent::Log("INFO", format!("Đã đạt mốc SM mục tiêu ({}). Dừng auto.", self.current_power)));
            return;
        }
        if self.paused || !self.profile.auto_enabled {
            self.set_state("Idle", "IDLE", "Giảm SM (Tạm dừng)");
            return;
        }
        let dest_map = self.override_map_id.unwrap_or(self.profile.target_map.max(0) as u16);
        let dest_zone = self.profile.target_zone.max(0) as i8;
        if st.pet_power > 0 {
            self.pet_power = st.pet_power;
        }

        if st.map_id == dest_map && st.zone_id == dest_zone {
            self.nav.cancel();
            self.yardat.on_target_zone_reached();
            if self.profile.victim_use_yardat {
                let anchor_id = self.party.anchor_char_id;
                let kep_ids = self.party.kep_char_ids.clone();
                if !self.yardat.try_send_friend(st.char_id, anchor_id, now_ms, pkts) {
                    for kid in kep_ids {
                        if kid != anchor_id && self.yardat.try_send_friend(st.char_id, kid, now_ms, pkts) {
                            break;
                        }
                    }
                }
            }
            if is_dead {
                self.alive_no_hit_since_ms = 0;
                self.last_alive_hp = 0;
                if self.dead_in_zone_since_ms == 0 { self.dead_in_zone_since_ms = now_ms; }
                if self.profile.is_home_tele() {
                    if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 800 {
                        self.last_dead_req_ms = now_ms;
                        pkts.push(tx::return_town_from_dead());
                    }
                    self.set_state("ReturningHome", "VICTIM_DEAD_HOME", "Đã chết — về nhà giữ 1 HP rồi tele lại...");
                    return;
                }
                let fb_ms = self.profile.victim_fallback_sec.max(0) as i64 * 1000;
                if fb_ms > 0 && self.party.ready_kep_count == 0 && now_ms - self.dead_in_zone_since_ms >= fb_ms {
                    if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 800 {
                        self.last_dead_req_ms = now_ms;
                        pkts.push(tx::return_town_from_dead());
                    }
                    self.set_state("ReturningHome", "VICTIM_DEAD_HOME", "Không còn Acc Kẹp trực — tự về nhà goback...");
                    return;
                }
                self.set_state("DropWait", "VICTIM_DEAD_WAIT", "Đã chết — chờ Acc Kẹp hồi sinh...");
                return;
            }
            self.dead_in_zone_since_ms = 0;

            // Disciple (Pet) follow + silent pet_info tracking when Namek revive targets pet/both
            if self.profile.is_pet_revive_enabled() {
                if let Some(pet) = spot_pet::find_my_pet(st) {
                    self.pet_hp = pet.hp.max(0);
                    self.pet_dead = pet.is_die || pet.hp <= 0;
                } else {
                    self.pet_dead = false;
                }
                let pet_died_now = self.pet_dead && !self.prev_pet_dead;
                self.prev_pet_dead = self.pet_dead;
                if st.have_pet && st.pet_status != 0 && (self.last_pet_status_ms == 0 || now_ms - self.last_pet_status_ms >= 5000) {
                    self.last_pet_status_ms = now_ms;
                    pkts.push(tx::pet_status(0)); // Đi theo
                }
                if pet_died_now || self.last_pet_info_ms == 0 || now_ms - self.last_pet_info_ms >= 8000 {
                    self.last_pet_info_ms = now_ms;
                    pkts.push(tx::pet_info());
                }
            } else {
                self.pet_dead = false;
            }

            // Pick dropped gold (76/188/189/190 or type 9) with bounded <= 96px hops
            if self.profile.victim_pick_gold && (self.last_pick_ms == 0 || now_ms - self.last_pick_ms >= 400) {
                let gold = st.items.iter().find(|it| {
                    (it.player_id == -1 || it.player_id == st.char_id)
                        && (matches!(it.template_id, 76 | 188 | 189 | 190) || world.item_type(it.template_id) == 9)
                }).cloned();
                if let Some(g) = gold {
                    self.last_pick_ms = now_ms;
                    if (st.cx - g.x).abs() > 65 || (st.cy - g.y).abs() > 65 {
                        teleport_to(st, g.x, g.y, true, pkts);
                    } else {
                        pkts.push(tx::pick_item(g.item_map_id));
                    }
                    self.set_state("DropWait", "VICTIM_PICK_GOLD", "Đang nhặt lại vàng rơi...");
                    return;
                }
            }

            if self.last_alive_hp < 0 || st.hp < self.last_alive_hp { self.alive_no_hit_since_ms = now_ms; }
            self.last_alive_hp = st.hp;
            if self.alive_no_hit_since_ms == 0 { self.alive_no_hit_since_ms = now_ms; }

            if self.profile.auto_mob_spot {
                if let Some((mx, my)) = spot_pet::find_zone_spot(st) {
                    if (st.cx - mx).abs() > 48 || (st.cy - my).abs() > 48 {
                        if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 220 {
                            self.last_move_ms = now_ms;
                            teleport_to(st, mx, my, true, pkts);
                        }
                        self.set_state("DropWait", "VICTIM_HUG_MOB", "Vào giữa 2 quái (không đánh)...");
                        return;
                    }
                }
            } else if self.profile.victim_x > 0 && ((st.cx - self.profile.victim_x as i16).abs() > 28 || (st.cy - self.profile.victim_y as i16).abs() > 42) {
                if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 220 {
                    self.last_move_ms = now_ms;
                    let ty = if self.profile.victim_y > 24 { self.profile.victim_y as i16 } else { st.cy };
                    teleport_to(st, self.profile.victim_x as i16, ty, true, pkts);
                }
                self.set_state("SelectingZone", "VICTIM_MOVE", "Đang về tọa độ đứng...");
                return;
            }

            if self.profile.victim_hug_mob
                && (self.profile.auto_mob_spot || self.profile.victim_x <= 0 || now_ms - self.alive_no_hit_since_ms >= 2500)
                && now_ms - self.alive_no_hit_since_ms >= 2500
                && (self.last_hug_ms == 0 || now_ms - self.last_hug_ms >= 450)
            {
                let nearest = st.mobs.iter()
                    .filter(|m| !m.is_die && m.hp > 0 && m.status != 0 && m.status != 1)
                    .min_by_key(|m| ((m.x - st.cx) as i64).pow(2) + ((m.y - st.cy) as i64).pow(2))
                    .cloned();
                if let Some(m) = nearest {
                    if (st.cx - m.x).abs() > 28 || (st.cy - m.y).abs() > 36 {
                        self.last_hug_ms = now_ms;
                        let tx_x = (m.x + if st.cx <= m.x { -12 } else { 12 }).max(24);
                        teleport_to(st, tx_x, m.y, true, pkts);
                        self.set_state("DropWait", "VICTIM_HUG_MOB", "Áp sát quái (không đánh)...");
                        return;
                    }
                }
            }
            let mode_lbl = if self.profile.is_home_tele() {
                "Yardat".to_string()
            } else {
                format!("Namek/{}", self.profile.revive_target)
            };
            self.set_state("DropWait", "VICTIM_STAND", &format!("Đứng K{} chờ quái [{}]...", dest_zone, mode_lbl));
            return;
        }

        self.pet_dead = false;
        // Outside target map/zone — NEVER pick chicken leg at home!
        if is_dead {
            if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 800 {
                self.last_dead_req_ms = now_ms;
                pkts.push(tx::return_town_from_dead());
            }
            self.set_state("ReturningHome", "RETURNING_HOME", "Chết ngoài map — về nhà goback...");
            return;
        }
        let yardat_wait_anchor = self.profile.victim_use_yardat
            && spot_pet::has_yardat(st, world).0
            && self.party.has_active_kep
            && !self.yardat.need_first_friend_walk;
        if yardat_wait_anchor && st.map_id != dest_map {
            self.nav.cancel();
            if self.party.has_anchor_ready_in_target(dest_map as i32, dest_zone as i32) {
                let kep_ids = self.party.kep_char_ids.clone();
                if self.yardat.try_goto_any(st, world, self.party.anchor_char_id, &kep_ids, now_ms, pkts) {
                    self.set_state("TravelFuture", "VICTIM_YARDAT", &format!("Tele Yardat thẳng sang M{} K{}...", dest_map, dest_zone));
                    return;
                }
                if !self.yardat.need_first_friend_walk {
                    self.set_state("TravelFuture", "VICTIM_WAIT_ANCHOR", &format!("Chờ nhịp tele Yardat sang M{} K{}...", dest_map, dest_zone));
                    return;
                }
            } else {
                self.set_state("TravelFuture", "VICTIM_WAIT_ANCHOR", &format!("Chờ Acc Kẹp vào vị trí M{} K{}...", dest_map, dest_zone));
                return;
            }
        }
        if self.profile.victim_use_yardat && self.party.has_anchor_in_target(dest_map as i32, dest_zone as i32) {
            let kep_ids = self.party.kep_char_ids.clone();
            if self.yardat.try_goto_any(st, world, self.party.anchor_char_id, &kep_ids, now_ms, pkts) {
                self.set_state("TravelFuture", "VICTIM_YARDAT", &format!("Tele Yardat M{} K{}...", dest_map, dest_zone));
                return;
            }
        }
        if st.map_id != dest_map {
            self.set_state("TravelFuture", "VICTIM_TRAVEL", &format!("Goback tới M{}...", dest_map));
            self.nav.goto(dest_map, st.map_id);
            pkts.extend(self.nav.tick(st, graph, world, self.profile.use_capsule, now_ms));
            return;
        }
        self.nav.cancel();
        if self.last_zone_ms == 0 || now_ms - self.last_zone_ms >= 2200 {
            self.last_zone_ms = now_ms;
            pkts.push(tx::request_change_zone(dest_zone));
        }
        self.set_state("SelectingZone", "VICTIM_ZONE", &format!("Đang vào K{}...", dest_zone));
    }

    pub fn detect_threat(&self, st: &SessionState) -> Option<String> {
        spot_pet::detect_threat(st, &self.party)
    }
}

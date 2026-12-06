use std::collections::HashSet;
use std::sync::Arc;

use crate::bot::profile::{FarmProfile, PartySync};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::{classify_maintenance, fold_vi, MaintenanceKind};
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::Navigator;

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
    friended_sent: HashSet<i32>,
    last_goto_ms: i64,
    goto_attempts: u8,
    goto_blocked_until: i64,
    last_equip_yardat_ms: i64,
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
            friended_sent: HashSet::new(),
            last_goto_ms: 0,
            goto_attempts: 0,
            goto_blocked_until: 0,
            last_equip_yardat_ms: 0,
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
        self.goto_attempts = 0;
        self.boss_dodge_until_ms = 0;
        self.dead_in_zone_since_ms = 0;
        self.victim_dead_since_ms = 0;
    }

    pub fn on_map_loaded(&mut self, map_id: u16, _now_ms: i64) {
        self.last_zone_ms = 0;
        self.goto_attempts = 0;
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
        let is_yd = |tid: i16| -> bool {
            if world.item_type(tid) != 5 {
                return false;
            }
            let n = fold_vi(&world.item_name(tid));
            n.contains("yardat") || n.contains("yardart") || n.contains("yadrat") || n.contains("tapsu")
        };
        let wearing = st.body.iter().flatten().any(|it| is_yd(it.template_id));
        let in_bag = st.bag.iter().flatten().any(|it| is_yd(it.template_id));
        (wearing || in_bag, wearing)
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
            if f.contains("khongtheden") || f.contains("chuaketban") {
                self.goto_blocked_until = now_ms + 20_000;
                self.goto_attempts = 0;
            }
        }

        // Handle paid ship skip (-105)
        if st.transport_pending {
            st.transport_pending = false;
            let allow_paid = if self.profile.is_kep() { self.profile.kep_fast_future } else { self.profile.fast_future };
            if allow_paid && (st.luong + st.luong_khoa) >= 1 {
                pkts.push(tx::transport_now());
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
                pkts.extend(self.nav.tick(st, graph, world, now_ms));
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
            self.set_state("Idle", "IDLE", "Acc Kẹp (Tạm dừng)");
            return;
        }
        if is_dead {
            if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 1500 {
                self.last_dead_req_ms = now_ms;
                pkts.push(tx::return_town_from_dead());
            }
            self.set_state("ReturningHome", "KEP_RETURN_HOME", "Acc Kẹp: Chết — về nhà hồi phục...");
            return;
        }
        if matches!(st.map_id, 21 | 22 | 23) && (st.hp < st.hp_max || st.mp < st.mp_max) {
            if let Some(im) = st.items.iter().find(|it| it.template_id == 74).cloned() {
                if self.last_pick_ms == 0 || now_ms - self.last_pick_ms >= 600 {
                    self.last_pick_ms = now_ms;
                    st.cx = im.x;
                    st.cy = im.y;
                    pkts.push(tx::char_move(false, im.x, Some(im.y)));
                    pkts.push(tx::pick_item(im.item_map_id));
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
                    self.boss_dodge_until_ms = now_ms + 40_000;
                    self.boss_dodge_threat = threat.clone();
                    let safe_z = if dest_zone == 14 { 13 } else { dest_zone + 1 };
                    if self.last_zone_ms == 0 || now_ms - self.last_zone_ms >= 2200 {
                        self.last_zone_ms = now_ms;
                        pkts.push(tx::request_change_zone(safe_z));
                        evs.push(BotEvent::Log("WARN", format!("Acc Kẹp phát hiện {} → né sang K{} (40s).", threat, safe_z)));
                    }
                    self.set_state("SelectingZone", "BOSS_DODGE", &format!("Acc Kẹp: Né {} sang K{}...", threat, safe_z));
                    return;
                }
            } else if now_ms < self.boss_dodge_until_ms {
                let rem = (self.boss_dodge_until_ms - now_ms + 999) / 1000;
                let th = self.boss_dodge_threat.clone();
                self.set_state("Paused", "BOSS_DODGE", &format!("Acc Kẹp: Né {} ({}s)...", th, rem));
                return;
            }
        }

        if st.map_id != dest_map || st.zone_id != dest_zone {
            if self.profile.kep_use_yardat && self.party.has_anchor_in_target(dest_map as i32, dest_zone as i32) {
                if self.try_yardat_goto(st, world, self.party.anchor_char_id, now_ms, pkts) {
                    self.set_state("TravelFuture", "KEP_YARDAT", &format!("Acc Kẹp: Tele Yardat M{} K{}...", dest_map, dest_zone));
                    return;
                }
            }
            if st.map_id != dest_map {
                self.set_state("TravelFuture", "KEP_TRAVEL", &format!("Acc Kẹp: Goback M{}...", dest_map));
                self.nav.goto(dest_map, st.map_id);
                pkts.extend(self.nav.tick(st, graph, world, now_ms));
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

        // Namek Heal skill (id=7) check (default 25s CD safety window)
        let has_heal = st.skill_ids.contains(&7);
        let cd_left = if has_heal {
            let last = st.skill_last_use_ms.get(&7).copied().unwrap_or(0);
            if last > 0 && now_ms - last < 25_250 { (25_250 - (now_ms - last)) as i32 } else { 0 }
        } else {
            0
        };
        let heal_ready = has_heal && cd_left == 0 && st.mp >= 50;
        self.heal_ready = heal_ready;
        self.heal_cd_ms = cd_left;

        if !self.profile.is_home_tele() {
            let dead_victim = st.others.iter().find(|c| {
                c.char_id > 0
                    && c.char_id != st.char_id
                    && (c.is_die || c.hp <= 0)
                    && self.party.is_managed_victim(c.char_id, &c.name)
            }).cloned();
            if dead_victim.is_some() {
                if self.victim_dead_since_ms == 0 { self.victim_dead_since_ms = now_ms; }
            } else {
                self.victim_dead_since_ms = 0;
            }
            let assigned = self.party.is_assigned_reviver(&self.account_id);
            let fallback = dead_victim.is_some() && self.party.revive_assignee_id.is_empty() && now_ms - self.victim_dead_since_ms >= 4000;
            if let Some(v) = dead_victim {
                if heal_ready && (assigned || fallback) {
                    if (st.cx - v.x).abs() > 60 || (st.cy - v.y).abs() > 60 {
                        if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 600 {
                            self.last_move_ms = now_ms;
                            let tx_x = (v.x + if st.cx <= v.x { -24 } else { 24 }).max(24);
                            st.cx = tx_x;
                            st.cy = v.y;
                            pkts.push(tx::char_move(false, tx_x, Some(v.y)));
                        }
                    } else if self.last_cast_ms == 0 || now_ms - self.last_cast_ms >= 800 {
                        self.last_cast_ms = now_ms;
                        st.skill_last_use_ms.insert(7, now_ms);
                        pkts.push(tx::select_skill(7));
                        let dir = if v.x >= st.cx { 1 } else { -1 };
                        pkts.push(tx::attack_char(v.char_id, dir));
                    }
                    self.set_state("Reviving", "KEP_REVIVING", &format!("Acc Kẹp: Hồi sinh {}...", v.name));
                    return;
                }
            }
        }

        // Hold KepX/KepY + Anti-AFK
        let stand_x = if self.profile.kep_x > 0 { self.profile.kep_x as i16 } else { st.cx };
        let stand_y = if self.profile.kep_y > 0 { self.profile.kep_y as i16 } else { st.cy };
        if self.profile.kep_x > 0 && ((st.cx - stand_x).abs() > 32 || (st.cy - stand_y).abs() > 48) {
            if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 1500 {
                self.last_move_ms = now_ms;
                st.cx = stand_x;
                st.cy = stand_y;
                pkts.push(tx::char_move(false, stand_x, Some(stand_y)));
            }
            self.set_state("SelectingZone", "KEP_MOVE", &format!("Acc Kẹp: Về ({},{})...", stand_x, stand_y));
            return;
        }
        self.step_kep_afk(st, stand_x, stand_y, now_ms, pkts);
        if self.profile.is_home_tele() {
            self.set_state("Idle", "KEP_STANDBY", &format!("Acc Kẹp: Giữ khu K{} (Mỏ neo Yardat)", dest_zone));
        } else if !heal_ready && cd_left > 0 {
            self.set_state("Idle", "KEP_COOLDOWN", &format!("Acc Kẹp: CD Trị thương ({}s)...", (cd_left + 999) / 1000));
        } else {
            self.set_state("Idle", "KEP_STANDBY", &format!("Acc Kẹp: Sẵn sàng hồi sinh (K{})", dest_zone));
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

        if st.map_id == dest_map && st.zone_id == dest_zone {
            self.nav.cancel();
            if self.profile.victim_use_yardat && self.party.anchor_char_id > 0 && self.party.anchor_char_id != st.char_id {
                if self.friended_sent.insert(self.party.anchor_char_id) {
                    pkts.push(tx::friend(1, self.party.anchor_char_id));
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

            // Pick dropped gold (76/188/189/190 or type 9)
            if self.profile.victim_pick_gold && (self.last_pick_ms == 0 || now_ms - self.last_pick_ms >= 450) {
                let gold = st.items.iter().find(|it| {
                    (it.player_id == -1 || it.player_id == st.char_id)
                        && (matches!(it.template_id, 76 | 188 | 189 | 190) || world.item_type(it.template_id) == 9)
                }).cloned();
                if let Some(g) = gold {
                    self.last_pick_ms = now_ms;
                    if (st.cx - g.x).abs() > 65 || (st.cy - g.y).abs() > 65 {
                        st.cx = g.x;
                        st.cy = g.y;
                        pkts.push(tx::char_move(false, g.x, Some(g.y)));
                    }
                    pkts.push(tx::pick_item(g.item_map_id));
                    self.set_state("DropWait", "VICTIM_PICK_GOLD", "Đang nhặt lại vàng rơi...");
                    return;
                }
            }

            if self.last_alive_hp < 0 || st.hp < self.last_alive_hp { self.alive_no_hit_since_ms = now_ms; }
            self.last_alive_hp = st.hp;
            if self.alive_no_hit_since_ms == 0 { self.alive_no_hit_since_ms = now_ms; }

            if self.profile.victim_x > 0 && ((st.cx - self.profile.victim_x as i16).abs() > 28 || (st.cy - self.profile.victim_y as i16).abs() > 42) {
                if self.last_move_ms == 0 || now_ms - self.last_move_ms >= 1500 {
                    self.last_move_ms = now_ms;
                    st.cx = self.profile.victim_x as i16;
                    st.cy = if self.profile.victim_y > 24 { self.profile.victim_y as i16 } else { st.cy };
                    pkts.push(tx::char_move(false, st.cx, Some(st.cy)));
                }
                self.set_state("SelectingZone", "VICTIM_MOVE", "Đang về tọa độ đứng...");
                return;
            }

            if self.profile.victim_hug_mob
                && (self.profile.victim_x <= 0 || now_ms - self.alive_no_hit_since_ms >= 2500)
                && (self.last_hug_ms == 0 || now_ms - self.last_hug_ms >= 2000)
            {
                let nearest = st.mobs.iter()
                    .filter(|m| !m.is_die && m.hp > 0 && m.status != 0 && m.status != 1)
                    .min_by_key(|m| ((m.x - st.cx) as i64).pow(2) + ((m.y - st.cy) as i64).pow(2))
                    .cloned();
                if let Some(m) = nearest {
                    if (st.cx - m.x).abs() > 28 || (st.cy - m.y).abs() > 36 {
                        self.last_hug_ms = now_ms;
                        let tx_x = (m.x + if st.cx <= m.x { -12 } else { 12 }).max(24);
                        st.cx = tx_x;
                        st.cy = m.y;
                        pkts.push(tx::char_move(false, tx_x, Some(m.y)));
                        self.set_state("DropWait", "VICTIM_HUG_MOB", "Áp sát quái (không đánh)...");
                        return;
                    }
                }
            }
            self.set_state("DropWait", "VICTIM_STAND", &format!("Đứng K{} chờ quái [{}]...", dest_zone, if self.profile.is_home_tele() { "Yardat" } else { "Namek" }));
            return;
        }

        // Outside target map/zone — NEVER pick chicken leg at home!
        if is_dead {
            if self.last_dead_req_ms == 0 || now_ms - self.last_dead_req_ms >= 800 {
                self.last_dead_req_ms = now_ms;
                pkts.push(tx::return_town_from_dead());
            }
            self.set_state("ReturningHome", "RETURNING_HOME", "Chết ngoài map — về nhà goback...");
            return;
        }
        if self.profile.victim_use_yardat && self.party.has_anchor_in_target(dest_map as i32, dest_zone as i32) {
            if self.try_yardat_goto(st, world, self.party.anchor_char_id, now_ms, pkts) {
                self.set_state("TravelFuture", "VICTIM_YARDAT", &format!("Tele Yardat M{} K{}...", dest_map, dest_zone));
                return;
            }
        }
        if st.map_id != dest_map {
            self.set_state("TravelFuture", "VICTIM_TRAVEL", &format!("Goback tới M{}...", dest_map));
            self.nav.goto(dest_map, st.map_id);
            pkts.extend(self.nav.tick(st, graph, world, now_ms));
            return;
        }
        self.nav.cancel();
        if self.last_zone_ms == 0 || now_ms - self.last_zone_ms >= 2200 {
            self.last_zone_ms = now_ms;
            pkts.push(tx::request_change_zone(dest_zone));
        }
        self.set_state("SelectingZone", "VICTIM_ZONE", &format!("Đang vào K{}...", dest_zone));
    }

    fn try_yardat_goto(
        &mut self,
        st: &SessionState,
        world: &SharedWorld,
        anchor_id: i32,
        now_ms: i64,
        pkts: &mut Vec<Packet>,
    ) -> bool {
        if anchor_id <= 0 || anchor_id == st.char_id || now_ms < self.goto_blocked_until {
            return false;
        }
        let (has_yd, wearing_yd) = Self::has_yardat(st, world);
        if !has_yd {
            return false;
        }
        if !wearing_yd {
            if self.last_equip_yardat_ms == 0 || now_ms - self.last_equip_yardat_ms >= 3500 {
                if let Some((idx, _)) = st.bag.iter().enumerate().find(|(_, s)| {
                    s.as_ref().map(|it| {
                        world.item_type(it.template_id) == 5 && {
                            let n = fold_vi(&world.item_name(it.template_id));
                            n.contains("yardat") || n.contains("yardart") || n.contains("tapsu")
                        }
                    }).unwrap_or(false)
                }) {
                    self.last_equip_yardat_ms = now_ms;
                    pkts.push(tx::get_item(4, idx as i8));
                }
            }
            return true;
        }
        if self.goto_attempts >= 2 {
            self.goto_blocked_until = now_ms + 20_000;
            self.goto_attempts = 0;
            return false;
        }
        if self.last_goto_ms == 0 || now_ms - self.last_goto_ms >= 3500 {
            self.last_goto_ms = now_ms;
            self.goto_attempts += 1;
            pkts.push(tx::goto_player(anchor_id));
        }
        true
    }

    fn detect_threat(&self, st: &SessionState) -> Option<String> {
        for ch in &st.others {
            if ch.is_die || ch.hp <= 0 || ch.char_id == st.char_id || (st.char_id > 0 && ch.char_id == -st.char_id) {
                continue;
            }
            if ch.char_id < 0 && ch.type_pk == 5 {
                return Some(if ch.name.is_empty() { "Boss".to_string() } else { format!("Boss {}", ch.name) });
            }
            if ch.char_id > 0 && !self.party.is_managed_ally(ch.char_id, &ch.name) && ch.type_pk == 3 {
                return Some(if ch.name.is_empty() { format!("PK {}", ch.char_id) } else { format!("PK {}", ch.name) });
            }
        }
        None
    }

    fn step_kep_afk(&mut self, st: &mut SessionState, sx: i16, sy: i16, now_ms: i64, pkts: &mut Vec<Packet>) {
        let mode = self.profile.kep_anti_afk.trim().to_ascii_lowercase();
        if mode == "none" {
            return;
        }
        let interval = if mode == "jump" { 10_000 } else { 12_000 };
        if self.last_anti_afk_ms > 0 && now_ms - self.last_anti_afk_ms < interval {
            return;
        }
        self.last_anti_afk_ms = now_ms;
        self.wiggle_toggle = !self.wiggle_toggle;
        if mode == "jump" {
            st.cx = sx;
            st.cy = if self.wiggle_toggle { (sy - 36).max(24) } else { sy };
            pkts.push(tx::char_move(true, st.cx, Some(st.cy)));
        } else {
            st.cx = (sx + if self.wiggle_toggle { 8 } else { -8 }).max(24);
            st.cy = sy;
            pkts.push(tx::char_move(false, st.cx, Some(st.cy)));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::state::{ItemMapState, OtherCharState};
    use std::path::Path;

    #[test]
    fn victim_home_tele_never_picks_chicken_and_stops_at_target_power() {
        let mut prof = FarmProfile::default();
        prof.role = "victim".into();
        prof.auto_enabled = true;
        prof.victim_mode = "home_tele".into();
        prof.target_map = 92;
        prof.target_zone = 5;
        prof.target_power = 100_000;
        let mut fsm = BotFsm::new(prof);
        let world = SharedWorld::load(Path::new("nonexistent"));
        let graph = Arc::new(MapGraph::nro_default());
        let mut st = SessionState::default();
        st.char_name = "vic".into();
        st.map_id = 21; // Home map with chicken leg
        st.hp = 1;
        st.hp_max = 1000;
        st.power = 200_000;
        st.items.push(ItemMapState { item_map_id: 9, template_id: 74, x: 100, y: 200, player_id: -1 });
        let (pkts, _) = fsm.tick(&mut st, &graph, &world, 1000);
        // Must NOT pick chicken leg (cmd -20)
        assert!(!pkts.iter().any(|p| p.cmd == -20));

        // Reach target power -> auto stops
        st.power = 95_000;
        let (_, evs) = fsm.tick(&mut st, &graph, &world, 2000);
        assert_eq!(fsm.status_code, "TARGET_REACHED");
        assert!(fsm.paused);
        assert!(!evs.is_empty());
    }

    #[test]
    fn kep_healer_casts_revive_only_when_assigned() {
        let mut prof = FarmProfile::default();
        prof.role = "kep".into();
        prof.auto_enabled = true;
        prof.target_map = 92;
        prof.target_zone = 5;
        let mut fsm = BotFsm::new(prof);
        fsm.account_id = "acc_k1".into();
        fsm.party.victim_char_id = 777;
        fsm.party.revive_assignee_id = "acc_k1".into();

        let world = SharedWorld::load(Path::new("nonexistent"));
        let graph = Arc::new(MapGraph::nro_default());
        let mut st = SessionState::default();
        st.char_id = 101;
        st.char_name = "namek1".into();
        st.map_id = 92;
        st.zone_id = 5;
        st.cx = 300;
        st.cy = 300;
        st.hp = 1000;
        st.hp_max = 1000;
        st.mp = 500;
        st.mp_max = 500;
        st.skill_ids = vec![7];
        st.others.push(OtherCharState {
            char_id: 777, clan_id: 0, name: "vic".into(), gender: 0, type_pk: 0,
            hp: 0, max_hp: 1000, x: 310, y: 300, is_die: true,
        });

        let (pkts, _) = fsm.tick(&mut st, &graph, &world, 5000);
        assert!(pkts.iter().any(|p| p.cmd == 34));  // select_skill(7)
        assert!(pkts.iter().any(|p| p.cmd == -60)); // attack_char(777)
        assert_eq!(fsm.status_code, "KEP_REVIVING");
    }
}

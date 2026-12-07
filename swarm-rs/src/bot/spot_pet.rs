use std::collections::HashSet;

use crate::bot::profile::PartySync;
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::{ItemSlot, MobState, OtherCharState, SessionState};
use crate::text::fold_vi;
use crate::world::shared::{SharedWorld, SkillMeta};

/// Ground truth from NRO v250 item table: ID=449, IconID=3745, Type=5, "Cải trang thành Người Vô Hình".
pub const INVISIBLE_ITEM_ID: i16 = 449;

pub fn is_yardat_slot(slot: &ItemSlot, world: &SharedWorld) -> bool {
    if world.item_type(slot.template_id) != 5 {
        return false;
    }
    let n = fold_vi(&world.item_name(slot.template_id));
    if n.contains("yardat") || n.contains("yardart") || n.contains("yadrat") || n.contains("tapsu") {
        return true;
    }
    for opt in &slot.options {
        let on = fold_vi(&world.item_option_name(opt.id));
        if on.contains("dichchuyen") || on.contains("tucthoi") {
            return true;
        }
    }
    false
}

pub fn has_yardat(st: &SessionState, world: &SharedWorld) -> (bool, bool) {
    let wearing = st.body.iter().flatten().any(|it| is_yardat_slot(it, world));
    let in_bag = st.bag.iter().flatten().any(|it| is_yardat_slot(it, world));
    (wearing || in_bag, wearing)
}

pub fn is_invisible_slot(slot: &ItemSlot, world: &SharedWorld) -> bool {
    if slot.template_id == INVISIBLE_ITEM_ID {
        return true;
    }
    if world.item_type(slot.template_id) != 5 {
        return false;
    }
    let name = fold_vi(&world.item_name(slot.template_id));
    if name.contains("vohinh") || name.contains("tanghinh") {
        return true;
    }
    let desc = fold_vi(&world.item_desc(slot.template_id));
    if desc.contains("vohinh") || desc.contains("tanghinh") || desc.contains("khongbiquai") || desc.contains("quaikhongdanh") {
        return true;
    }
    for opt in &slot.options {
        let on = fold_vi(&world.item_option_name(opt.id));
        if on.contains("vohinh") || on.contains("tanghinh") || on.contains("khongbiquai") || on.contains("quaikhongdanh") {
            return true;
        }
    }
    false
}

pub fn has_invisible(st: &SessionState, world: &SharedWorld) -> (bool, bool) {
    let wearing = st.body.iter().flatten().any(|it| is_invisible_slot(it, world));
    let in_bag = st.bag.iter().flatten().any(|it| is_invisible_slot(it, world));
    (wearing || in_bag, wearing)
}

pub fn find_invisible_bag_idx(st: &SessionState, world: &SharedWorld) -> Option<usize> {
    st.bag
        .iter()
        .enumerate()
        .find(|(_, s)| s.as_ref().map(|it| is_invisible_slot(it, world)).unwrap_or(false))
        .map(|(i, _)| i)
}

/// Find the midpoint between 2 same-floor normal mobs (`|y1-y2| <= 48`, `dx <= 220`),
/// maximizing nearby mob overlap so a Victim teleporting onto Acc Kẹp takes instant x2+ aggro.
pub fn compute_best_mob_midpoint(mobs: &[MobState]) -> Option<(i16, i16)> {
    let mut pts: Vec<(i16, i16)> = Vec::with_capacity(mobs.len());
    for m in mobs {
        if m.is_boss || m.level_boss != 0 {
            continue;
        }
        let mx = if m.x_first > 0 { m.x_first } else { m.x };
        let my = if m.y_first > 0 { m.y_first } else { m.y };
        if mx <= 24 || my <= 24 {
            continue;
        }
        pts.push((mx, my));
    }
    if pts.is_empty() {
        return None;
    }
    if pts.len() == 1 {
        return Some(pts[0]);
    }

    let mut best: Option<((i16, i16), i32, i32, i32)> = None; // (pos, score_cluster, dist_ideal, dx)
    for i in 0..pts.len() {
        for j in (i + 1)..pts.len() {
            let (x1, y1) = pts[i];
            let (x2, y2) = pts[j];
            if (y1 - y2).abs() > 48 {
                continue;
            }
            let dx = (x1 - x2).abs() as i32;
            if dx > 220 {
                continue;
            }
            let mid_x = ((x1 as i32 + x2 as i32) / 2) as i16;
            let mid_y = y1.max(y2);
            let cluster = pts
                .iter()
                .filter(|&&(px, py)| (px - mid_x).abs() <= 125 && (py - mid_y).abs() <= 48)
                .count() as i32;
            let non_overlap_bonus = if dx >= 12 { 10 } else { 0 };
            let score = cluster * 100 + non_overlap_bonus;
            let ideal_err = (dx - 95).abs();
            let better = match best {
                None => true,
                Some((_, bs, bi, bdx)) => {
                    score > bs || (score == bs && (ideal_err < bi || (ideal_err == bi && dx < bdx)))
                }
            };
            if better {
                best = Some(((mid_x, mid_y), score, ideal_err, dx));
            }
        }
    }
    if let Some((pos, _, _, _)) = best {
        return Some(pos);
    }
    Some(pts[0])
}

pub fn find_zone_spot(st: &SessionState) -> Option<(i16, i16)> {
    let (mx, my) = compute_best_mob_midpoint(&st.mobs)?;
    let snapped_y = if let Some(grid) = st.map_grid.as_ref() {
        grid.find_floor_y(&st.tile_types, mx, my)
    } else {
        my
    };
    Some((mx, snapped_y))
}

/// Returns `(target_char, is_pet)` for Namek Revive (`char` / `pet` / `both`).
/// NRO v250 Disciple (Pet) uses `char_id == -owner_char_id` with `type_pk != 5` (Boss has `type_pk == 5`).
pub fn find_dead_revive_target(
    st: &SessionState,
    party: &PartySync,
    revive_target: &str,
) -> Option<(OtherCharState, bool)> {
    let mode = revive_target.trim().to_ascii_lowercase();
    let want_char = mode != "pet";
    let want_pet = mode == "pet" || mode == "both";

    let mut dead_pet: Option<OtherCharState> = None;
    for c in &st.others {
        if c.char_id == st.char_id || (!c.is_die && c.hp > 0) {
            continue;
        }
        if want_char && c.char_id > 0 && party.is_managed_victim(c.char_id, &c.name) {
            return Some((c.clone(), false));
        }
        if want_pet
            && dead_pet.is_none()
            && c.char_id < 0
            && c.type_pk != 5
            && party.is_managed_victim(-c.char_id, "")
        {
            dead_pet = Some(c.clone());
        }
    }
    dead_pet.map(|p| (p, true))
}

pub fn find_my_pet(st: &SessionState) -> Option<&OtherCharState> {
    if st.char_id <= 0 {
        return None;
    }
    let pet_id = -st.char_id;
    st.others.iter().find(|c| c.char_id == pet_id && c.type_pk != 5)
}

pub fn resolve_heal_skill(st: &SessionState, world: &SharedWorld) -> Option<SkillMeta> {
    let has_skill_table = world.meta.read().map(|m| m.has_skill).unwrap_or(false);
    if has_skill_table {
        for &sid in &st.skill_ids {
            if let Some(meta) = world.skill_meta(sid) {
                if meta.template_id == 7 {
                    return Some(meta);
                }
            }
        }
        return None;
    }
    if st.skill_ids.contains(&7) {
        Some(SkillMeta {
            skill_id: 7,
            template_id: 7,
            name: "Tri thuong".to_string(),
            skill_type: 2,
            mana_use_type: 0,
            mana_use: 50,
            cooldown_ms: 25_000,
            dx: 60,
            dy: 60,
            damage: 0,
        })
    } else {
        None
    }
}

pub fn required_mana(st: &SessionState, meta: &SkillMeta) -> i64 {
    match meta.mana_use_type {
        1 => ((st.mp_max.max(0) * (meta.mana_use.max(0) as i64)) + 99) / 100,
        2 => 1,
        _ => meta.mana_use.max(0) as i64,
    }
}

pub fn pick_dodge_zone(st: &SessionState, dest_zone: i8) -> i8 {
    if let Some(z) = st
        .zones
        .iter()
        .filter(|z| z.zone_id != dest_zone && z.num_players < z.max_players)
        .min_by_key(|z| z.num_players)
    {
        return z.zone_id;
    }
    if dest_zone > 0 { dest_zone - 1 } else { 1 }
}

pub fn detect_threat(st: &SessionState, party: &PartySync) -> Option<String> {
    for ch in &st.others {
        if ch.is_die || ch.hp <= 0 || ch.char_id == st.char_id || (st.char_id > 0 && ch.char_id == -st.char_id) {
            continue;
        }
        if ch.char_id < 0 && ch.type_pk == 5 {
            return Some(if ch.name.is_empty() { "Boss".to_string() } else { format!("Boss {}", ch.name) });
        }
        if ch.char_id > 0 && !party.is_managed_ally(ch.char_id, &ch.name) {
            let hostile = ch.type_pk == 3
                || ch.c_flag == 8
                || (st.c_flag != 0 && ch.c_flag != 0 && st.c_flag != ch.c_flag);
            if hostile {
                return Some(if ch.name.is_empty() { format!("PK {}", ch.char_id) } else { format!("PK {}", ch.name) });
            }
        }
    }
    None
}

pub fn step_kep_afk(
    mode_raw: &str,
    st: &mut SessionState,
    sx: i16,
    sy: i16,
    now_ms: i64,
    last_anti_afk_ms: &mut i64,
    wiggle_toggle: &mut bool,
    pkts: &mut Vec<Packet>,
) {
    let mode = mode_raw.trim().to_ascii_lowercase();
    if mode == "none" {
        return;
    }
    let interval = if mode == "jump" { 10_000 } else { 12_000 };
    if *last_anti_afk_ms > 0 && now_ms - *last_anti_afk_ms < interval {
        return;
    }
    *last_anti_afk_ms = now_ms;
    *wiggle_toggle = !*wiggle_toggle;
    if mode == "jump" {
        st.cx = sx;
        st.cy = if *wiggle_toggle { (sy - 36).max(24) } else { sy };
        pkts.push(tx::char_move(true, st.cx, Some(st.cy)));
    } else {
        st.cx = (sx + if *wiggle_toggle { 8 } else { -8 }).max(24);
        st.cy = sy;
        pkts.push(tx::char_move(false, st.cx, Some(st.cy)));
    }
}

/// Encapsulates Yardat equip/goto/friend retry state so `BotFsm` stays concise and modular.
#[derive(Default)]
pub struct YardatGotoHelper {
    pub friended_sent: HashSet<i32>,
    pub last_friend_send_ms: i64,
    pub last_goto_ms: i64,
    pub last_goto_target_id: i32,
    pub goto_attempts: u8,
    pub goto_total_fails: u8,
    pub need_first_friend_walk: bool,
    pub equip_attempts: u8,
    pub goto_blocked_until: i64,
    pub last_equip_yardat_ms: i64,
}

impl YardatGotoHelper {
    pub fn on_reconnect(&mut self) {
        self.goto_attempts = 0;
        self.goto_total_fails = 0;
        self.need_first_friend_walk = false;
        self.equip_attempts = 0;
        self.last_goto_target_id = 0;
        self.friended_sent.clear();
    }

    pub fn on_map_loaded(&mut self) {
        self.goto_attempts = 0;
        self.equip_attempts = 0;
    }

    pub fn on_target_zone_reached(&mut self) {
        self.need_first_friend_walk = false;
        self.goto_total_fails = 0;
    }

    pub fn on_notice(&mut self, folded: &str, now_ms: i64) {
        if folded.contains("khongtheden") || folded.contains("chuaketban") {
            if folded.contains("chuaketban") {
                if self.last_goto_target_id > 0 {
                    self.friended_sent.remove(&self.last_goto_target_id);
                }
                self.need_first_friend_walk = true;
            }
            self.goto_blocked_until = now_ms + 20_000;
            self.goto_attempts = 0;
        }
    }

    pub fn try_send_friend(&mut self, my_char_id: i32, target_id: i32, now_ms: i64, pkts: &mut Vec<Packet>) -> bool {
        if target_id <= 0 || target_id == my_char_id || self.friended_sent.contains(&target_id) {
            return false;
        }
        if self.last_friend_send_ms > 0 && now_ms - self.last_friend_send_ms < 1800 {
            return false;
        }
        self.last_friend_send_ms = now_ms;
        self.friended_sent.insert(target_id);
        pkts.push(tx::friend(1, target_id));
        true
    }

    pub fn try_goto_any(
        &mut self,
        st: &SessionState,
        world: &SharedWorld,
        primary_id: i32,
        kep_ids: &[i32],
        now_ms: i64,
        pkts: &mut Vec<Packet>,
    ) -> bool {
        let mut candidates: Vec<i32> = Vec::with_capacity(kep_ids.len() + 1);
        if primary_id > 0 && primary_id != st.char_id {
            candidates.push(primary_id);
        }
        for &kid in kep_ids {
            if kid > 0 && kid != st.char_id && !candidates.contains(&kid) {
                candidates.push(kid);
            }
        }
        if candidates.is_empty() {
            return false;
        }
        let idx = (self.goto_attempts as usize) % candidates.len();
        self.try_goto(st, world, candidates[idx], now_ms, pkts)
    }

    fn try_goto(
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
        let (has_yd, wearing_yd) = has_yardat(st, world);
        if !has_yd {
            return false;
        }
        if !wearing_yd {
            if self.equip_attempts >= 3 {
                self.goto_blocked_until = now_ms + 20_000;
                self.equip_attempts = 0;
                self.goto_total_fails = self.goto_total_fails.saturating_add(1);
                if self.goto_total_fails >= 3 {
                    self.need_first_friend_walk = true;
                }
                return false;
            }
            if self.last_equip_yardat_ms == 0 || now_ms - self.last_equip_yardat_ms >= 3500 {
                if let Some((idx, _)) = st.bag.iter().enumerate().find(|(_, s)| {
                    s.as_ref().map(|it| is_yardat_slot(it, world)).unwrap_or(false)
                }) {
                    self.last_equip_yardat_ms = now_ms;
                    self.equip_attempts = self.equip_attempts.saturating_add(1);
                    pkts.push(tx::get_item(4, idx as i8));
                } else {
                    self.goto_blocked_until = now_ms + 20_000;
                    return false;
                }
            }
            return true;
        }
        self.equip_attempts = 0;
        if self.goto_attempts >= 2 {
            self.goto_blocked_until = now_ms + 20_000;
            self.goto_attempts = 0;
            self.goto_total_fails = self.goto_total_fails.saturating_add(1);
            if self.goto_total_fails >= 3 {
                self.need_first_friend_walk = true;
            }
            return false;
        }
        if self.last_goto_ms == 0 || now_ms - self.last_goto_ms >= 3500 {
            self.last_goto_ms = now_ms;
            self.last_goto_target_id = anchor_id;
            self.goto_attempts += 1;
            pkts.push(tx::goto_player(anchor_id));
        }
        true
    }
}

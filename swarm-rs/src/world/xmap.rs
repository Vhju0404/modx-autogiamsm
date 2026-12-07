use std::collections::HashMap;

use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::capsule::{CapsuleNav, CapsuleStep};
use crate::world::graph::{EdgeKind, MapGraph, PortalSide, RouteEdge};
use crate::world::pathfind;
use crate::world::shared::{compute_bounded_step_y, is_air_map, is_offline_map, SharedWorld};

/// Per-session navigation controller mirroring `MapRouter.cs` with tile-grid BFS + Capsule shortcut.
/// Note: NEVER auto-picks chicken leg at home maps so 1-HP Yardat Victim mode stays at 1 HP.
#[derive(Default)]
pub struct Navigator {
    pub target_map: Option<u16>,
    pub route: Vec<RouteEdge>,
    pub step_idx: usize,
    pub step_started_ms: i64,
    pub last_move_ms: i64,
    pub last_change_req_ms: i64,
    pub last_npc_ms: i64,
    pub step_stalls: u8,
    pub replan_count: u8,
    pub portal_probe_mode: u8,
    pub last_progress_ms: i64,
    pub last_progress_x: i16,
    pub last_progress_y: i16,
    pub capsule: CapsuleNav,
    pub penalties: HashMap<(u16, u16), i64>,
}

impl Navigator {
    pub fn goto(&mut self, goal: u16, cur_map: u16) {
        if cur_map == goal {
            self.cancel();
            return;
        }
        if self.target_map == Some(goal) {
            return;
        }
        self.target_map = Some(goal);
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.last_progress_ms = 0;
        self.last_change_req_ms = 0;
        self.capsule.reset();
    }

    pub fn cancel(&mut self) {
        self.target_map = None;
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.last_progress_ms = 0;
        self.capsule.reset();
    }

    pub fn on_map_loaded(&mut self, map_id: u16, now_ms: i64) {
        self.last_change_req_ms = 0;
        self.step_stalls = 0;
        self.portal_probe_mode = 0;
        self.last_progress_ms = now_ms;
        self.capsule.on_map_changed();
        if self.target_map == Some(map_id) {
            self.cancel();
            return;
        }
        if let Some(edge) = self.route.get(self.step_idx) {
            if edge.to_map == map_id {
                self.step_idx += 1;
                self.step_started_ms = now_ms;
                return;
            }
        }
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        graph: &MapGraph,
        world: &SharedWorld,
        use_capsule: bool,
        now_ms: i64,
    ) -> Vec<Packet> {
        let mut out = Vec::new();
        let goal = match self.target_map {
            Some(g) => g,
            None => return out,
        };
        if st.map_id == goal {
            self.cancel();
            return out;
        }
        if st.transport_pending {
            self.step_started_ms = now_ms;
            self.last_progress_ms = now_ms;
            return out;
        }
        if st.is_loading_map || st.is_die || now_ms - st.map_entered_ms < 650 {
            return out;
        }
        if st.last_reset_point_ms > 0 && now_ms - st.last_reset_point_ms < 350 {
            return out;
        }

        let need_plan = self.route.is_empty()
            || self.step_idx >= self.route.len()
            || self.route[self.step_idx].from_map != st.map_id;
        if need_plan {
            if let Some(p) = graph.find_path(st.map_id, goal, st.gender, &self.penalties, now_ms) {
                self.route = p;
                self.step_idx = 0;
                self.step_started_ms = now_ms;
                self.step_stalls = 0;
            } else {
                self.route.clear();
                self.step_idx = 0;
            }
        }

        if use_capsule {
            let walk_remain = self.route.len().saturating_sub(self.step_idx);
            match self.capsule.try_step(st, goal, walk_remain, graph, world, &self.penalties, now_ms, &mut out) {
                CapsuleStep::Waiting => return out,
                CapsuleStep::Jumped => {
                    self.last_change_req_ms = now_ms;
                    self.step_started_ms = now_ms;
                    return out;
                }
                CapsuleStep::None => {}
            }
        }

        if self.route.is_empty() || self.step_idx >= self.route.len() {
            self.cancel();
            return out;
        }

        let edge = match self.route.get(self.step_idx).cloned() {
            Some(e) => e,
            None => return out,
        };

        if self.last_progress_ms == 0 {
            self.last_progress_ms = now_ms;
            self.last_progress_x = st.cx;
            self.last_progress_y = st.cy;
        } else if (st.cx - self.last_progress_x).abs() + (st.cy - self.last_progress_y).abs() >= 24 {
            self.last_progress_x = st.cx;
            self.last_progress_y = st.cy;
            self.last_progress_ms = now_ms;
        }

        let no_progress = self.last_progress_ms > 0 && now_ms - self.last_progress_ms >= 6000;
        let hard_timeout = self.step_started_ms > 0 && now_ms - self.step_started_ms >= 22_000;
        if no_progress || hard_timeout || (st.reset_point_count >= 10 && edge.kind == EdgeKind::Portal) {
            self.step_stalls = self.step_stalls.saturating_add(1);
            self.step_started_ms = now_ms;
            self.last_progress_ms = now_ms;
            self.last_change_req_ms = 0;
            if self.step_stalls == 1 && edge.kind == EdgeKind::Portal && st.reset_point_count < 10 {
                self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
                let away_x = if st.cx > 140 { st.cx - 84 } else { st.cx + 84 };
                teleport_to(st, away_x, st.cy, true, &mut out);
                return out;
            }
            st.reset_point_count = 0;
            self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
            self.penalties.insert((edge.from_map, edge.to_map), now_ms + 45_000);
            self.route.clear();
            self.step_idx = 0;
            self.replan_count = self.replan_count.saturating_add(1);
            if self.replan_count > 6 {
                self.cancel();
            }
            return out;
        }

        match edge.kind {
            EdgeKind::Portal => self.step_portal(st, &edge, world, now_ms, &mut out),
            EdgeKind::DropCoord => self.step_drop(st, &edge, now_ms, &mut out),
            EdgeKind::NpcMenu => self.step_npc(st, &edge, now_ms, &mut out),
        }
        out
    }

    fn step_portal(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        world: &SharedWorld,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        let dst_name_fold = fold_vi(&world.map_name(edge.to_map));
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(1200);

        let mut chosen = None;
        for wp in &st.waypoints {
            if !dst_name_fold.is_empty() && fold_vi(&wp.name).contains(&dst_name_fold) {
                chosen = Some(wp.clone());
                break;
            }
        }
        if chosen.is_none() {
            chosen = match edge.side {
                PortalSide::Left => st.waypoints.iter().min_by_key(|w| w.min_x).cloned(),
                PortalSide::Right => st.waypoints.iter().max_by_key(|w| w.max_x).cloned(),
                PortalSide::Center | PortalSide::Auto => {
                    st.waypoints.iter().find(|w| w.is_enter).or_else(|| st.waypoints.first()).cloned()
                }
            };
        }

        let Some(wp) = chosen else { return };
        let max_valid_x = (map_w - 10).max(10);
        let is_left_edge = !wp.is_enter && wp.max_x <= 60;
        let is_right_edge = !wp.is_enter && map_w > 120 && wp.min_x >= map_w - 60;
        let tx = if is_left_edge {
            (wp.max_x - 4).clamp(10, wp.max_x.min(max_valid_x))
        } else if is_right_edge {
            (wp.min_x + 4).clamp(wp.min_x, max_valid_x)
        } else {
            ((wp.min_x + wp.max_x) / 2).clamp(10, max_valid_x)
        };
        let floor_y = st
            .map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, tx, wp.max_y))
            .unwrap_or(wp.max_y);
        let ty = if !wp.is_enter && (floor_y - wp.max_y).abs() <= 36 {
            floor_y.clamp(wp.min_y, wp.max_y)
        } else {
            wp.max_y
        };

        if now_ms - self.last_change_req_ms < 1100 {
            return;
        }
        let inside_before = is_inside_wp(st.cx, st.cy, &wp, st.map_id);
        if !inside_before {
            if now_ms - self.last_move_ms < 165 {
                return;
            }
            self.last_move_ms = now_ms;
            let near_portal = (st.cx - tx).abs() <= 140 && (st.cy - ty).abs() <= 140;
            let hop_cap = if st.reset_point_count >= 2 || near_portal { 48 } else { 96 };
            if !teleport_to_capped(st, tx, ty, false, hop_cap, out) {
                return;
            }
        } else {
            let on_air = st
                .map_grid
                .as_ref()
                .map(|g| g.tile_type_at_pixel(&st.tile_types, st.cx, st.cy) == 0)
                .unwrap_or(false);
            out.push(tx::char_move(on_air, st.cx, Some(st.cy)));
            st.cx_send = st.cx;
            st.cy_send = st.cy;
        }
        if is_inside_wp(st.cx, st.cy, &wp, st.map_id) {
            self.last_change_req_ms = now_ms;
            let use_offline = wp.is_offline || is_offline_map(edge.to_map) || st.is_training_map();
            if use_offline {
                out.push(tx::get_map_offline());
            } else {
                out.push(tx::request_change_map());
            }
        }
    }

    fn step_drop(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if now_ms - self.last_change_req_ms < 900 {
            return;
        }
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(600);
        let map_h = st.map_grid.as_ref().map(|g| g.pxh()).unwrap_or(600);
        let tx = if edge.target_x > 0 { edge.target_x.clamp(24, (map_w - 24).max(24)) } else { map_w / 2 };
        let ty = if is_air_map(st.map_id) && map_h > 48 { map_h - 24 } else { edge.target_y.max(24) };

        if now_ms - self.last_move_ms < 140 {
            return;
        }
        self.last_move_ms = now_ms;
        let arrived = teleport_to(st, tx, ty, false, out);
        if arrived || (is_air_map(st.map_id) && st.cy >= map_h - 48) {
            self.last_change_req_ms = now_ms;
            out.push(tx::request_change_map());
        }
    }

    fn step_npc(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if let Some(menu) = st.menu.clone() {
            if now_ms - self.last_npc_ms < 450 {
                return;
            }
            self.last_npc_ms = now_ms;
            let mut pick: Option<i8> = None;
            for (idx, opt) in menu.options.iter().enumerate() {
                let fo = fold_vi(opt);
                if edge.menu_hints.iter().any(|h| fo.contains(h)) {
                    pick = Some(idx as i8);
                    break;
                }
            }
            if pick.is_none() && edge.fallback_idx >= 0 && (edge.fallback_idx as usize) < menu.options.len() {
                pick = Some(edge.fallback_idx);
            }
            if let Some(sel) = pick {
                st.menu = None;
                out.push(if menu.use_cmd22 {
                    tx::menu(menu.npc_id as i8, sel, 0)
                } else {
                    tx::confirm_menu(menu.npc_id, sel)
                });
            }
            return;
        }
        if let Some(npc) = st.npcs.iter().find(|n| n.template_id as i16 == edge.npc_id).cloned() {
            if (st.cx - npc.x).abs() > 60 || (st.cy - npc.y).abs() > 60 {
                if now_ms - self.last_move_ms >= 140 {
                    self.last_move_ms = now_ms;
                    teleport_to(st, npc.x, npc.y, true, out);
                }
                return;
            }
            if now_ms - self.last_npc_ms >= 1000 {
                self.last_npc_ms = now_ms;
                st.last_opened_npc_id = edge.npc_id;
                out.push(tx::open_menu(edge.npc_id));
            }
        } else if self.step_started_ms > 0 && now_ms - self.step_started_ms >= 1800 {
            self.penalties.insert((edge.from_map, edge.to_map), now_ms + 45_000);
            self.route.clear();
            self.step_idx = 0;
            self.step_started_ms = now_ms;
            self.replan_count = self.replan_count.saturating_add(1);
            if self.replan_count > 6 {
                self.cancel();
            }
        }
    }
}

fn is_inside_wp(cx: i16, cy: i16, wp: &crate::state::Waypoint, map_id: u16) -> bool {
    if (map_id == 47 || is_air_map(map_id)) && cy <= wp.min_y + wp.max_y && cx > wp.min_x && cx < wp.max_x {
        return true;
    }
    cx >= wp.min_x && cx <= wp.max_x && cy >= wp.min_y && cy <= wp.max_y
}

/// Anti-RESET_POINT bounded movement: tile-grid BFS + bounded hop (`<= 96px`, `<= 48px` after RESET_POINT).
pub fn teleport_to(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    out: &mut Vec<Packet>,
) -> bool {
    let cap = if st.reset_point_count >= 2 { 48 } else { 96 };
    teleport_to_capped(st, dst_x, dst_y, snap_floor, cap, out)
}

pub fn teleport_to_capped(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    max_hop_px: i16,
    out: &mut Vec<Packet>,
) -> bool {
    let max_safe_hop: i16 = max_hop_px.clamp(36, 144);
    let max_w = st.map_grid.as_ref().map(|g| (g.pxw() - 2).max(20)).unwrap_or(2000);
    let max_h = st.map_grid.as_ref().map(|g| (g.pxh() - 2).max(20)).unwrap_or(1000);
    let tx = dst_x.clamp(2, max_w);
    let air = is_air_map(st.map_id);
    let ty = if snap_floor && !air {
        st.map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, tx, dst_y))
            .unwrap_or(dst_y)
            .clamp(2, max_h)
    } else {
        dst_y.clamp(2, max_h)
    };

    let dx = tx - st.cx;
    let dy = ty - st.cy;
    let adx = dx.abs();
    let ady = dy.abs();

    if st.cy > max_h || st.cx > max_w {
        let nx = if st.cx > max_w { (st.cx - max_safe_hop).max(max_w) } else { st.cx };
        let ny = if st.cy > max_h { (st.cy - max_safe_hop).max(max_h) } else { st.cy };
        emit_move(st, nx, ny, true, out);
        return false;
    }

    if !air {
        if let Some(grid) = st.map_grid.as_ref() {
            if let Some((bfs_x, bfs_y, bfs_reached)) =
                pathfind::find_next_hop(grid, &st.tile_types, st.cx, st.cy, tx, ty, max_safe_hop)
            {
                if !bfs_reached {
                    let nx = bfs_x.clamp(st.cx.saturating_sub(max_safe_hop), st.cx.saturating_add(max_safe_hop)).clamp(2, max_w);
                    let ny = bfs_y.clamp(st.cy.saturating_sub(max_safe_hop), st.cy.saturating_add(max_safe_hop)).clamp(2, max_h);
                    let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                    emit_move(st, nx, ny, on_air, out);
                    return false;
                }
            } else if adx > max_safe_hop || ady > max_safe_hop {
                let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
                let raw_ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
                let mid_x = (st.cx + nx) / 2;
                let surface_y = grid
                    .find_floor_y(&st.tile_types, nx, 24)
                    .min(grid.find_floor_y(&st.tile_types, mid_x, 24));
                let ny = compute_bounded_step_y(st.cy, raw_ny, surface_y, max_safe_hop, false, air).clamp(2, max_h);
                let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                emit_move(st, nx, ny, on_air, out);
                return false;
            }
        } else if adx > max_safe_hop || ady > max_safe_hop {
            let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
            let ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
            emit_move(st, nx, ny, false, out);
            return false;
        }
    } else if adx > max_safe_hop || ady > max_safe_hop {
        let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
        let ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
        emit_move(st, nx, ny, true, out);
        return false;
    }

    let nx = tx.clamp(st.cx.saturating_sub(max_safe_hop), st.cx.saturating_add(max_safe_hop)).clamp(2, max_w);
    let ny = ty.clamp(st.cy.saturating_sub(max_safe_hop), st.cy.saturating_add(max_safe_hop)).clamp(2, max_h);
    let arrived = nx == tx && ny == ty;
    let on_air = st
        .map_grid
        .as_ref()
        .map(|g| g.tile_type_at_pixel(&st.tile_types, nx, ny) == 0)
        .unwrap_or(false);
    emit_move(st, nx, ny, on_air, out);
    arrived
}

fn emit_move(st: &mut SessionState, nx: i16, ny: i16, on_air: bool, out: &mut Vec<Packet>) {
    st.cdir = if nx >= st.cx { 1 } else { -1 };
    let y_changed = ny != st.cy;
    st.cx = nx;
    st.cy = ny;
    st.cx_send = nx;
    st.cy_send = ny;
    out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
}

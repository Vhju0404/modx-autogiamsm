use std::sync::Arc;
use std::time::Duration;

use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::TcpStream;
use tokio::sync::mpsc;
use tokio::time::sleep;

use crate::bot::fsm::BotFsm;
use crate::bot::spot_pet;
use crate::state::SessionState;
use crate::world::shared::SharedWorld;

#[derive(Debug, Clone, Deserialize)]
pub struct ServerCmd {
    pub cmd: String,
    #[serde(flatten)]
    pub data: serde_json::Value,
}

#[derive(Serialize)]
struct HelloMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    role: &'a str,
    pid: u32,
}

#[derive(Serialize)]
struct LogMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    level: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct MaintMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct CaptchaMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    request_id: &'a str,
    image_b64: String,
    hint: &'a str,
}

#[derive(Serialize)]
struct TelemetryFlat<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    role: &'a str,
    char_id: i32,
    char_name: String,
    pos_x: i16,
    pos_y: i16,
    pid: u32,
    in_game: bool,
    is_dead: bool,
    heal_ready: bool,
    heal_cd_ms: i32,
    auto_enabled: bool,
    state: String,
    status_code: String,
    status: String,
    map_id: i32,
    map_name: String,
    zone_id: i8,
    other_players: usize,
    c_flag: i8,
    hp: i64,
    hp_max: i64,
    mp: i64,
    mp_max: i64,
    damage: i64,
    defense: i32,
    crit: i8,
    potential: i64,
    has_yardat: bool,
    wearing_yardat: bool,
    wearing_invisible: bool,
    spot_ready: bool,
    pet_dead: bool,
    pet_hp: i64,
    pet_power: i64,
    game_speed: f64,
    current_power: i64,
    initial_power: i64,
    reduced_power: i64,
    last_drop: i64,
    death_count: i32,
    drop_per_min: i64,
    target_power: i64,
}

pub struct HubBridge {
    account_id: String,
    username: String,
    out_tx: mpsc::Sender<String>,
    pub in_rx: mpsc::Receiver<ServerCmd>,
    cap_seq: u32,
}

impl HubBridge {
    pub fn connect(port: u16, account_id: String, username: String, role: String) -> Self {
        let (out_tx, mut out_rx) = mpsc::channel::<String>(32);
        let (in_tx, in_rx) = mpsc::channel::<ServerCmd>(16);
        let acc = account_id.clone();
        let usr = username.clone();

        tokio::spawn(async move {
            let addr = std::net::SocketAddr::from(([127, 0, 0, 1], port));
            let hello = serde_json::to_string(&HelloMsg {
                msg_type: "hello",
                account_id: &acc,
                username: &usr,
                role: &role,
                pid: std::process::id(),
            })
            .unwrap_or_default();

            let ping = format!("{{\"type\":\"ping\",\"account_id\":\"{}\"}}", acc);

            loop {
                match TcpStream::connect(addr).await {
                    Ok(stream) => {
                        let _ = stream.set_nodelay(true);
                        let (rd, mut wr) = stream.into_split();
                        if wr.write_all(format!("{}\n", hello).as_bytes()).await.is_err() {
                            sleep(Duration::from_secs(1)).await;
                            continue;
                        }
                        let mut lines = BufReader::with_capacity(1024, rd).lines();
                        let mut idle_hb = tokio::time::interval(Duration::from_secs(6));
                        idle_hb.tick().await;
                        let mut last_tx = tokio::time::Instant::now();
                        loop {
                            tokio::select! {
                                line = lines.next_line() => {
                                    match line {
                                        Ok(Some(l)) => {
                                            if let Ok(cmd) = serde_json::from_str::<ServerCmd>(&l) {
                                                let _ = in_tx.try_send(cmd);
                                            }
                                        }
                                        _ => break,
                                    }
                                }
                                maybe_out = out_rx.recv() => {
                                    match maybe_out {
                                        Some(msg) => {
                                            last_tx = tokio::time::Instant::now();
                                            if wr.write_all(format!("{}\n", msg).as_bytes()).await.is_err() {
                                                break;
                                            }
                                        }
                                        None => return,
                                    }
                                }
                                _ = idle_hb.tick() => {
                                    if last_tx.elapsed() >= Duration::from_secs(5) {
                                        last_tx = tokio::time::Instant::now();
                                        if wr.write_all(format!("{}\n", ping).as_bytes()).await.is_err() {
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    Err(_) => {
                        if out_rx.is_closed() {
                            return;
                        }
                    }
                }
                sleep(Duration::from_secs(1)).await;
            }
        });

        Self { account_id, username, out_tx, in_rx, cap_seq: 0 }
    }

    pub fn send_log(&self, level: &str, message: &str) {
        let m = LogMsg {
            msg_type: "log",
            account_id: &self.account_id,
            username: &self.username,
            level,
            message,
        };
        if let Ok(line) = serde_json::to_string(&m) {
            let _ = self.out_tx.try_send(line);
        }
    }

    pub fn send_server_maint(&self, message: &str) {
        let m = MaintMsg {
            msg_type: "server_maint",
            account_id: &self.account_id,
            username: &self.username,
            message,
        };
        if let Ok(line) = serde_json::to_string(&m) {
            let _ = self.out_tx.try_send(line);
        }
    }

    pub fn send_captcha(&mut self, png_bytes: &[u8], hint: &str) -> String {
        self.cap_seq += 1;
        let req_id = format!("cap_rs_{}_{}", std::process::id(), self.cap_seq);
        let m = CaptchaMsg {
            msg_type: "captcha_solve",
            account_id: &self.account_id,
            username: &self.username,
            request_id: &req_id,
            image_b64: base64_encode(png_bytes),
            hint,
        };
        if let Ok(line) = serde_json::to_string(&m) {
            let _ = self.out_tx.try_send(line);
        }
        req_id
    }

    pub fn send_telemetry(&self, st: &SessionState, fsm: &BotFsm, world: &Arc<SharedWorld>, now_ms: i64) {
        let in_game = st.in_world();
        let (has_yd, wear_yd) = if in_game { BotFsm::has_yardat(st, world) } else { (false, false) };
        let (_, wear_inv) = if in_game { spot_pet::has_invisible(st, world) } else { (false, false) };
        let body = TelemetryFlat {
            msg_type: "telemetry",
            account_id: &self.account_id,
            username: &self.username,
            role: &fsm.profile.role,
            char_id: if in_game { st.char_id } else { 0 },
            char_name: if in_game { st.char_name.clone() } else { String::new() },
            pos_x: if in_game { st.cx } else { 0 },
            pos_y: if in_game { st.cy } else { 0 },
            pid: std::process::id(),
            in_game,
            is_dead: in_game && (st.is_die || st.hp <= 0),
            heal_ready: fsm.profile.is_kep() && fsm.heal_ready,
            heal_cd_ms: if fsm.profile.is_kep() { fsm.heal_cd_ms } else { 0 },
            auto_enabled: !fsm.paused && fsm.profile.auto_enabled,
            state: fsm.state_name.clone(),
            status_code: fsm.status_code.clone(),
            status: fsm.status_text.clone(),
            map_id: if in_game { st.map_id as i32 } else { -1 },
            map_name: if in_game { st.map_name.clone() } else { String::new() },
            zone_id: if in_game { st.zone_id } else { -1 },
            other_players: if in_game { st.count_other_players() } else { 0 },
            c_flag: if in_game { st.c_flag } else { 0 },
            hp: if in_game { st.hp } else { 0 },
            hp_max: if in_game { st.hp_max } else { 0 },
            mp: if in_game { st.mp } else { 0 },
            mp_max: if in_game { st.mp_max } else { 0 },
            damage: if in_game { st.dam_goc as i64 } else { 0 },
            defense: if in_game { st.def_goc } else { 0 },
            crit: if in_game { st.crit_goc } else { 0 },
            potential: if in_game { st.potential } else { 0 },
            has_yardat: has_yd,
            wearing_yardat: wear_yd,
            wearing_invisible: wear_inv,
            spot_ready: fsm.profile.is_kep() && fsm.spot_ready,
            pet_dead: !fsm.profile.is_kep() && fsm.pet_dead,
            pet_hp: if !fsm.profile.is_kep() { fsm.pet_hp } else { 0 },
            pet_power: if !fsm.profile.is_kep() { fsm.pet_power } else { 0 },
            game_speed: fsm.profile.game_speed,
            current_power: if fsm.current_power > 0 { fsm.current_power } else if in_game { st.power } else { 0 },
            initial_power: fsm.initial_power,
            reduced_power: fsm.reduced_power,
            last_drop: fsm.last_drop,
            death_count: fsm.death_count,
            drop_per_min: fsm.drop_per_min(now_ms),
            target_power: fsm.profile.target_power,
        };
        if let Ok(line) = serde_json::to_string(&body) {
            let _ = self.out_tx.try_send(line);
        }
    }
}

fn base64_encode(input: &[u8]) -> String {
    const T: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity((input.len() + 2) / 3 * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(T[((n >> 18) & 63) as usize] as char);
        out.push(T[((n >> 12) & 63) as usize] as char);
        out.push(if chunk.len() > 1 { T[((n >> 6) & 63) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { T[(n & 63) as usize] as char } else { '=' });
    }
    out
}

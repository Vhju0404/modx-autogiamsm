use serde::Deserialize;

#[derive(Clone, Debug, Deserialize)]
#[serde(default)]
pub struct FarmProfile {
    pub role: String,
    pub auto_enabled: bool,
    pub target_map: i32,
    pub target_zone: i32,

    pub kep_x: i32,
    pub kep_y: i32,
    pub auto_mob_spot: bool,
    pub kep_use_invisible: bool,
    pub revive_target: String,
    pub kep_anti_afk: String,
    pub kep_auto_bean: bool,
    pub kep_ask_bean: bool,
    pub kep_use_yardat: bool,
    pub kep_fast_future: bool,

    pub victim_mode: String,
    pub target_power: i64,
    pub victim_x: i32,
    pub victim_y: i32,
    pub victim_hug_mob: bool,
    pub victim_use_yardat: bool,
    pub victim_pick_gold: bool,
    pub victim_fallback_sec: i32,
    pub use_capsule: bool,
    pub fast_future: bool,

    pub boss_dodge: bool,
    pub auto_captcha: bool,
    pub game_speed: f64,
    pub preferred_gender: i8,
    pub char_name_prefix: String,
}

impl Default for FarmProfile {
    fn default() -> Self {
        Self {
            role: "victim".to_string(),
            auto_enabled: false,
            target_map: 92,
            target_zone: 5,
            kep_x: 0,
            kep_y: 0,
            auto_mob_spot: true,
            kep_use_invisible: true,
            revive_target: "char".to_string(),
            kep_anti_afk: "wiggle".to_string(),
            kep_auto_bean: true,
            kep_ask_bean: true,
            kep_use_yardat: false,
            kep_fast_future: false,
            victim_mode: "kep_revive".to_string(),
            target_power: 0,
            victim_x: 0,
            victim_y: 0,
            victim_hug_mob: true,
            victim_use_yardat: true,
            victim_pick_gold: true,
            victim_fallback_sec: 45,
            use_capsule: true,
            fast_future: false,
            boss_dodge: true,
            auto_captcha: true,
            game_speed: 2.0,
            preferred_gender: -1,
            char_name_prefix: "mx".to_string(),
        }
    }
}

impl FarmProfile {
    pub fn is_kep(&self) -> bool {
        let r = self.role.trim().to_ascii_lowercase();
        matches!(r.as_str(), "kep" | "pem" | "buff" | "namek")
    }

    pub fn is_home_tele(&self) -> bool {
        self.victim_mode.trim().eq_ignore_ascii_case("home_tele")
    }

    pub fn is_pet_revive_enabled(&self) -> bool {
        if self.is_home_tele() {
            return false;
        }
        matches!(self.revive_target.trim().to_ascii_lowercase().as_str(), "pet" | "both")
    }
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(default)]
pub struct PartySync {
    pub target_map_id: i32,
    pub target_zone_id: i32,
    pub anchor_char_id: i32,
    pub anchor_map_id: i32,
    pub anchor_zone_id: i32,
    pub anchor_ready: bool,
    pub has_active_kep: bool,
    pub kep_char_ids: Vec<i32>,
    pub ready_kep_count: i32,
    pub victim_char_id: i32,
    pub victim_dead: bool,
    pub victim_pet_dead: bool,
    pub revive_target: String,
    pub victim_x: i32,
    pub victim_y: i32,
    pub revive_assignee_id: String,
    pub victim_char_ids: Vec<i32>,
    pub victim_names: Vec<String>,
    pub ally_char_ids: Vec<i32>,
    pub ally_names: Vec<String>,
}

impl PartySync {
    pub fn is_assigned_reviver(&self, acc_id: &str) -> bool {
        !self.revive_assignee_id.is_empty() && self.revive_assignee_id.eq_ignore_ascii_case(acc_id)
    }

    pub fn has_anchor_in_target(&self, map_id: i32, zone_id: i32) -> bool {
        self.anchor_char_id > 0 && self.anchor_map_id == map_id && self.anchor_zone_id == zone_id
    }

    pub fn has_anchor_ready_in_target(&self, map_id: i32, zone_id: i32) -> bool {
        self.has_anchor_in_target(map_id, zone_id) && self.anchor_ready
    }

    pub fn is_managed_victim(&self, char_id: i32, name: &str) -> bool {
        if char_id > 0 && (char_id == self.victim_char_id || self.victim_char_ids.contains(&char_id)) {
            return true;
        }
        let clean = strip_clan_tag(name);
        !clean.is_empty() && self.victim_names.iter().any(|n| n.eq_ignore_ascii_case(name.trim()) || n.eq_ignore_ascii_case(clean))
    }

    pub fn is_managed_ally(&self, char_id: i32, name: &str) -> bool {
        if char_id > 0 && (char_id == self.anchor_char_id || self.ally_char_ids.contains(&char_id) || self.kep_char_ids.contains(&char_id)) {
            return true;
        }
        let clean = strip_clan_tag(name);
        !clean.is_empty() && self.ally_names.iter().any(|n| n.eq_ignore_ascii_case(name.trim()) || n.eq_ignore_ascii_case(clean))
    }
}

pub fn strip_clan_tag(name: &str) -> &str {
    let s = name.trim();
    if let Some(rest) = s.strip_prefix('[') {
        if let Some(pos) = rest.find(']') {
            return rest[pos + 1..].trim();
        }
    }
    s
}

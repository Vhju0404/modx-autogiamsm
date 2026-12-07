use std::path::Path;
use std::sync::Arc;

use crate::bot::fsm::BotFsm;
use crate::bot::profile::FarmProfile;
use crate::proto::codec::{Packet, Writer};
use crate::proto::rx;
use crate::state::{ItemMapState, ItemSlot, OtherCharState, SessionState};
use crate::world::graph::MapGraph;
use crate::world::shared::{ItemTemplateMeta, SharedWorld, SkillMeta};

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
    st.map_id = 21;
    st.hp = 1;
    st.hp_max = 1000;
    st.power = 200_000;
    st.items.push(ItemMapState { item_map_id: 9, template_id: 74, x: 100, y: 200, player_id: -1 });
    let (pkts, _) = fsm.tick(&mut st, &graph, &world, 1000);
    assert!(!pkts.iter().any(|p| p.cmd == -20));

    // Simulate real server ME_DIE (-17) packet with lowered cPower=95_000
    let mut w = Writer::with_capacity(16);
    w.write_i8(0);
    w.write_i16(120);
    w.write_i16(240);
    w.write_raw(&95_000i64.to_be_bytes());
    let _ = rx::handle_packet(&Packet { cmd: -17, data: w.into_bytes() }, &mut st, &world, 1500);
    assert!(st.is_die);
    assert_eq!(st.power, 95_000);

    let (_, evs) = fsm.tick(&mut st, &graph, &world, 2000);
    assert_eq!(fsm.reduced_power, 105_000);
    assert_eq!(fsm.status_code, "TARGET_REACHED");
    assert!(fsm.paused);
    assert!(!evs.is_empty());
}

#[test]
fn rx_other_die_and_mob_attack_other_and_flag_threat() {
    let world = SharedWorld::load(Path::new("nonexistent"));
    let mut st = SessionState::default();
    st.char_id = 101;
    st.others.push(OtherCharState {
        char_id: 777, clan_id: 0, name: "vic".into(), gender: 0, type_pk: 0, c_flag: 0,
        hp: 5000, max_hp: 5000, x: 100, y: 200, is_die: false,
    });
    st.others.push(OtherCharState {
        char_id: 888, clan_id: 0, name: "pkman".into(), gender: 0, type_pk: 0, c_flag: 0,
        hp: 9000, max_hp: 9000, x: 150, y: 200, is_die: false,
    });

    // cmd=-10 mob attacks other char 777 -> hp drops to 1000
    let mut w10 = Writer::with_capacity(24);
    w10.write_u8(0);
    w10.write_i32(777);
    w10.write_raw(&1000i64.to_be_bytes());
    w10.write_raw(&500i64.to_be_bytes());
    let _ = rx::handle_packet(&Packet { cmd: -10, data: w10.into_bytes() }, &mut st, &world, 1000);
    assert_eq!(st.others[0].hp, 1000);
    assert!(!st.others[0].is_die);

    // cmd=-8 other char 777 dies at (310, 300)
    let mut w8 = Writer::with_capacity(12);
    w8.write_i32(777);
    w8.write_i8(0);
    w8.write_i16(310);
    w8.write_i16(300);
    let _ = rx::handle_packet(&Packet { cmd: -8, data: w8.into_bytes() }, &mut st, &world, 1200);
    assert!(st.others[0].is_die);
    assert_eq!(st.others[0].hp, 0);
    assert_eq!((st.others[0].x, st.others[0].y), (310, 300));

    // cmd=-103 act=1 sets black flag (8) on player 888 -> detect_threat triggers
    let mut w103 = Writer::with_capacity(8);
    w103.write_i8(1);
    w103.write_i32(888);
    w103.write_i8(8);
    let _ = rx::handle_packet(&Packet { cmd: -103, data: w103.into_bytes() }, &mut st, &world, 1300);
    assert_eq!(st.others[1].c_flag, 8);

    let fsm = BotFsm::new(FarmProfile::default());
    let threat = fsm.detect_threat(&st);
    assert_eq!(threat.as_deref(), Some("PK pkman"));
}

#[test]
fn kep_resolves_real_skill_instance_id_not_template_7_literal() {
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
    {
        let mut m = world.meta.write().unwrap();
        m.has_skill = true;
        // skill_id 7 is Demon Lv1 (template_id = 1), NOT Heal!
        m.skills.insert(7, SkillMeta {
            skill_id: 7, template_id: 1, name: "Demon".into(), skill_type: 1,
            mana_use_type: 0, mana_use: 10, cooldown_ms: 500, dx: 60, dy: 60, damage: 100,
        });
        // skill_id 49 is Tri Thuong Lv7 (template_id = 7, 12s CD, 20% MP)
        m.skills.insert(49, SkillMeta {
            skill_id: 49, template_id: 7, name: "Tri thuong".into(), skill_type: 2,
            mana_use_type: 1, mana_use: 20, cooldown_ms: 12_000, dx: 80, dy: 80, damage: 0,
        });
    }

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
    st.others.push(OtherCharState {
        char_id: 777, clan_id: 0, name: "vic".into(), gender: 0, type_pk: 0, c_flag: 0,
        hp: 0, max_hp: 1000, x: 310, y: 300, is_die: true,
    });

    // Only Demon Lv1 (skill_id=7, template=1) -> must NOT cast revive!
    st.skill_ids = vec![7];
    let (pkts0, _) = fsm.tick(&mut st, &graph, &world, 5000);
    assert!(!pkts0.iter().any(|p| p.cmd == -60));
    assert!(!fsm.heal_ready);

    // Learned Tri Thuong Lv7 (skill_id=49, template=7) -> casts select_skill(7) + attack_char(777)
    st.skill_ids = vec![7, 49];
    let (pkts1, _) = fsm.tick(&mut st, &graph, &world, 5000);
    assert!(pkts1.iter().any(|p| p.cmd == 34));
    assert!(pkts1.iter().any(|p| p.cmd == -60));
    assert_eq!(fsm.status_code, "KEP_REVIVING");

    // 13s later (> 12.25s real CD, < old hardcoded 25.25s) -> ready again!
    let (_, _) = fsm.tick(&mut st, &graph, &world, 18_000);
    assert!(fsm.heal_ready);
}

#[test]
fn yardat_yadrat_spelling_and_equip_cap_fallback() {
    let mut prof = FarmProfile::default();
    prof.role = "victim".into();
    prof.auto_enabled = true;
    prof.victim_use_yardat = true;
    prof.target_map = 92;
    prof.target_zone = 5;
    let mut fsm = BotFsm::new(prof);
    fsm.party.anchor_char_id = 555;
    fsm.party.anchor_map_id = 92;
    fsm.party.anchor_zone_id = 5;

    let world = SharedWorld::load(Path::new("nonexistent"));
    {
        let mut m = world.meta.write().unwrap();
        m.has_item = true;
        m.items.insert(592, ItemTemplateMeta {
            id: 592, item_type: 5, gender: 3, name: "Cải trang Yadrat".into(), description: String::new(), str_require: 0,
        });
    }
    let graph = Arc::new(MapGraph::nro_default());
    let mut st = SessionState::default();
    st.char_id = 777;
    st.char_name = "vic".into();
    st.map_id = 21;
    st.hp = 1;
    st.hp_max = 1000;
    st.bag = vec![Some(ItemSlot { template_id: 592, quantity: 1, index_ui: 0, options: vec![] })];

    // 3 equip attempts send get_item(4, 0), 4th falls back to XMap instead of infinite loop
    for step in 0..3 {
        let (pkts, _) = fsm.tick(&mut st, &graph, &world, 1000 + step * 4000);
        assert!(pkts.iter().any(|p| p.cmd == -40), "attempt {} should send equip", step);
        assert_eq!(fsm.status_code, "VICTIM_YARDAT");
    }
    let (_, _) = fsm.tick(&mut st, &graph, &world, 15_000);
    assert_eq!(fsm.status_code, "VICTIM_TRAVEL");
}

#[test]
fn yardat_detected_via_item_option_template() {
    use crate::state::ItemOption;
    let world = SharedWorld::load(Path::new("nonexistent"));
    {
        let mut m = world.meta.write().unwrap();
        m.has_item = true;
        m.items.insert(605, ItemTemplateMeta {
            id: 605, item_type: 5, gender: 3, name: "Cải trang Võ sĩ".into(), description: String::new(), str_require: 0,
        });
        m.item_options.insert(29, "Dịch chuyển tức thời".into());
    }
    let mut st = SessionState::default();
    st.body = vec![Some(ItemSlot {
        template_id: 605,
        quantity: 1,
        index_ui: 5,
        options: vec![ItemOption { id: 29, param: 0 }],
    })];
    let (has_yd, wear_yd) = BotFsm::has_yardat(&st, &world);
    assert!(has_yd && wear_yd);
}

#[test]
fn kep_auto_mob_midpoint_and_invisible_id449_skips_anti_afk() {
    use crate::bot::spot_pet;
    use crate::state::MobState;

    let mut prof = FarmProfile::default();
    prof.role = "kep".into();
    prof.auto_enabled = true;
    prof.auto_mob_spot = true;
    prof.kep_use_invisible = true;
    prof.victim_mode = "home_tele".into();
    prof.target_map = 100;
    prof.target_zone = 5;
    let mut fsm = BotFsm::new(prof);

    let world = SharedWorld::load(Path::new("nonexistent"));
    {
        let mut m = world.meta.write().unwrap();
        m.has_item = true;
        m.items.insert(449, ItemTemplateMeta {
            id: 449,
            item_type: 5,
            gender: 3,
            name: "Cải trang".into(),
            description: "Cải trang thành Người Vô Hình".into(),
            str_require: 1_500_000,
        });
    }
    let graph = Arc::new(MapGraph::nro_default());
    let mut st = SessionState::default();
    st.char_id = 101;
    st.gender = 0; // non-Namek
    st.map_id = 100;
    st.zone_id = 5;
    st.cx = 100;
    st.cy = 288;
    st.hp = 5000;
    st.hp_max = 5000;
    st.bag = vec![Some(ItemSlot { template_id: 449, quantity: 1, index_ui: 0, options: vec![] })];
    st.mobs = vec![
        MobState { mob_id: 0, template_id: 50, hp: 5000, max_hp: 5000, x: 300, y: 288, x_first: 300, y_first: 288, status: 5, level_boss: 0, is_boss: false, is_die: false },
        MobState { mob_id: 1, template_id: 50, hp: 5000, max_hp: 5000, x: 400, y: 288, x_first: 400, y_first: 288, status: 5, level_boss: 0, is_boss: false, is_die: false },
    ];

    // Step 1: equips invisible ID=449 from bag
    let (pkts1, _) = fsm.tick(&mut st, &graph, &world, 1000);
    assert!(pkts1.iter().any(|p| p.cmd == -40));
    assert_eq!(fsm.status_code, "KEP_INVISIBLE");
    assert!(!fsm.spot_ready);

    // Move ID 449 to body -> Step 2: moves to 2-mob midpoint (350, 288)
    st.body = st.bag.clone();
    st.bag.clear();
    assert!(spot_pet::has_invisible(&st, &world).1);

    let (pkts2, _) = fsm.tick(&mut st, &graph, &world, 2000);
    assert!(pkts2.iter().any(|p| p.cmd == -7));
    assert_eq!(fsm.status_code, "KEP_AUTO_SPOT");

    // Arrive at (350, 288) -> spot_ready = true, AND anti-AFK emits ZERO move packets while invisible!
    st.cx = 350;
    st.cy = 288;
    let (pkts3, _) = fsm.tick(&mut st, &graph, &world, 20_000);
    assert!(fsm.spot_ready);
    assert_eq!(fsm.status_code, "KEP_STANDBY");
    assert!(!pkts3.iter().any(|p| p.cmd == -7), "invisible kep must NOT wiggle/break stealth");
}

#[test]
fn victim_yardat_waits_at_home_until_anchor_ready_then_teles_zero_ship() {
    let mut prof = FarmProfile::default();
    prof.role = "victim".into();
    prof.auto_enabled = true;
    prof.victim_mode = "home_tele".into();
    prof.victim_use_yardat = true;
    prof.target_map = 100;
    prof.target_zone = 5;
    let mut fsm = BotFsm::new(prof);
    fsm.party.has_active_kep = true;
    fsm.party.anchor_char_id = 555;
    fsm.party.anchor_map_id = 92; // Acc Kep still walking toward M100!
    fsm.party.anchor_zone_id = 0;
    fsm.party.anchor_ready = false;

    let world = SharedWorld::load(Path::new("nonexistent"));
    {
        let mut m = world.meta.write().unwrap();
        m.has_item = true;
        m.items.insert(592, ItemTemplateMeta {
            id: 592, item_type: 5, gender: 3, name: "Cải trang Yadrat".into(), description: String::new(), str_require: 0,
        });
    }
    let graph = Arc::new(MapGraph::nro_default());
    let mut st = SessionState::default();
    st.char_id = 777;
    st.map_id = 21;
    st.hp = 1;
    st.hp_max = 1000;
    st.body = vec![Some(ItemSlot { template_id: 592, quantity: 1, index_ui: 5, options: vec![] })];

    // While Acc Kep hasn't reached M100 K5 spot -> Victim stays at home, ZERO movement/ship!
    let (pkts1, _) = fsm.tick(&mut st, &graph, &world, 1000);
    assert_eq!(fsm.status_code, "VICTIM_WAIT_ANCHOR");
    assert!(pkts1.is_empty(), "victim with Yardat must NOT board ship/walk while waiting for anchor");

    // Acc Kep reaches M100 K5 2-mob midpoint -> anchor_ready = true -> Victim sends goto_player(555) straight from Home!
    fsm.party.anchor_map_id = 100;
    fsm.party.anchor_zone_id = 5;
    fsm.party.anchor_ready = true;
    let (pkts2, _) = fsm.tick(&mut st, &graph, &world, 2000);
    assert_eq!(fsm.status_code, "VICTIM_YARDAT");
    assert!(pkts2.iter().any(|p| p.cmd == 18), "must emit cmd=18 goto_player straight from Home");
}

#[test]
fn kep_revives_victim_pet_negative_char_id_and_ignores_boss() {
    let mut prof = FarmProfile::default();
    prof.role = "kep".into();
    prof.auto_enabled = true;
    prof.victim_mode = "kep_revive".into();
    prof.revive_target = "pet".into();
    prof.target_map = 92;
    prof.target_zone = 5;
    let mut fsm = BotFsm::new(prof);
    fsm.account_id = "acc_nm".into();
    fsm.party.victim_char_id = 777;
    fsm.party.revive_assignee_id = "acc_nm".into();
    fsm.party.revive_target = "pet".into();

    let world = SharedWorld::load(Path::new("nonexistent"));
    {
        let mut m = world.meta.write().unwrap();
        m.has_skill = true;
        m.skills.insert(49, SkillMeta {
            skill_id: 49, template_id: 7, name: "Tri thuong".into(), skill_type: 2,
            mana_use_type: 0, mana_use: 50, cooldown_ms: 10_000, dx: 80, dy: 80, damage: 0,
        });
    }
    let graph = Arc::new(MapGraph::nro_default());
    let mut st = SessionState::default();
    st.char_id = 101;
    st.gender = 1;
    st.map_id = 92;
    st.zone_id = 5;
    st.cx = 300;
    st.cy = 300;
    st.hp = 1000;
    st.hp_max = 1000;
    st.mp = 500;
    st.mp_max = 500;
    st.skill_ids = vec![49];
    // Boss with negative char_id & type_pk=5 must be ignored; Pet with char_id=-777 & type_pk=0 must be revived!
    st.others.push(OtherCharState {
        char_id: -777, clan_id: -1, name: "Boss Fake".into(), gender: 0, type_pk: 5, c_flag: 0,
        hp: 0, max_hp: 1000, x: 305, y: 300, is_die: true,
    });
    let (pkts_boss, _) = fsm.tick(&mut st, &graph, &world, 5000);
    assert!(!pkts_boss.iter().any(|p| p.cmd == -60), "must never revive Boss type_pk=5");

    st.others.clear();
    st.others.push(OtherCharState {
        char_id: -777, clan_id: -1, name: "Đệ tử".into(), gender: 0, type_pk: 0, c_flag: 0,
        hp: 0, max_hp: 1000, x: 305, y: 300, is_die: true,
    });
    let (pkts_pet, _) = fsm.tick(&mut st, &graph, &world, 6000);
    assert!(pkts_pet.iter().any(|p| p.cmd == -60), "must revive Pet with char_id=-777");
    assert_eq!(fsm.status_code, "KEP_REVIVING_PET");
}

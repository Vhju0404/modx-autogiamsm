using System;
using System.Text.Json;

namespace Mod.PowerDrop;

public static class PowerDropSelfTest
{
    public static void Run(Action<string, bool> check)
    {
        var tracker = new PowerTracker();
        tracker.OnPowerObserved(1_500_000_000L, 1000);
        tracker.OnPlayerDied(1_495_000_000L, 61000);
        check("PowerDrop.TrackerDropAndRate",
            tracker.ReducedPower == 5_000_000L && tracker.DeathCount == 1 && tracker.GetDropPerMin(61000) == 5_000_000L);
        check("PowerDrop.TrackerTargetReached",
            !tracker.HasReachedTarget(1_000_000_000L) && tracker.HasReachedTarget(1_500_000_000L));

        var party = new PartySyncState();
        const string syncJson = """{"target_map_id":92,"target_zone_id":5,"anchor_char_id":101,"anchor_map_id":92,"anchor_zone_id":5,"kep_char_ids":[101,102],"ready_kep_count":2,"victim_char_id":201,"victim_char_name":"[Clan]VictimA","revive_assignee_id":"acc_k1"}""";
        using (var doc = JsonDocument.Parse(syncJson)) party.ApplyFromJson(doc.RootElement);
        check("PowerDrop.PartySyncAndAssignee",
            party.HasAnchorInTargetZone(92, 5) && party.IsAssignedReviver("acc_k1") &&
            party.IsManagedVictim(201, "") && party.IsManagedVictim(0, "VictimA") && party.IsManagedAlly(101, ""));

        var cfg = new PowerDropConfig();
        const string cfgJson = """{"role":"namek","target_map":92,"target_zone":5,"victim_mode":"home_tele","target_power":50000000,"fast_future":true}""";
        using (var doc = JsonDocument.Parse(cfgJson)) cfg.ApplyFromJson(doc.RootElement);
        check("PowerDrop.ConfigJsonApply",
            cfg.IsKepRole && cfg.IsHomeTeleMode && cfg.TargetPower == 50_000_000L && cfg.FastFutureShip);
    }
}

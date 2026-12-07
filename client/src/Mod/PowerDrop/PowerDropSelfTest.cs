using System;
using System.Collections.Generic;
using System.Text.Json;
using Mod.Core;
using ModKit;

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
        const string cfgJson = """{"role":"namek","target_map":92,"target_zone":5,"victim_mode":"home_tele","target_power":50000000,"fast_future":true,"win_w":300,"win_h":195}""";
        using (var doc = JsonDocument.Parse(cfgJson)) cfg.ApplyFromJson(doc.RootElement);
        check("PowerDrop.ConfigJsonApply",
            cfg.IsKepRole && cfg.IsHomeTeleMode && cfg.TargetPower == 50_000_000L && cfg.FastFutureShip && cfg.WinW == 300 && cfg.WinH == 195);

        // Verify launch JSON contract: serverHost/serverPort/width/height parsed into ModConfig
        ModConfig.ResetForTest();
        ModConfig.ParseLaunchJson("""{"serverHost":"custom.nro.test","serverPort":14499,"width":300,"height":195,"gameSpeed":2.5}""");
        bool launchOk = ModConfig.CustomHost == "custom.nro.test" && ModConfig.CustomPort == 14499
            && ModConfig.LaunchWidth == 300 && ModConfig.LaunchHeight == 195 && System.Math.Abs(ModConfig.GameSpeed - 2.5) < 0.01;
        ModConfig.ResetForTest();
        check("PowerDrop.LaunchJsonContract", launchOk);

        // Verify EcoRender Blackout -> Full restores LowGraphic = false
        EcoRender.Apply(EcoMode.Blackout);
        bool ecoBlack = EcoRender.IsBlackout && ModConfig.LowGraphic;
        EcoRender.Apply(EcoMode.Full);
        bool ecoRestored = !EcoRender.IsBlackout && !ModConfig.LowGraphic;
        check("PowerDrop.EcoRenderFullRestore", ecoBlack && ecoRestored);

        // Verify Responsive HUD Layouts (Micro / Compact flush-right + chat-on R clearance / Wide / Blackout)
        var layMicro = ModHudRenderer.ComputeLayout(300, 195, 200, 140, false, hideWorldChat: true);
        var layCompactHidden = ModHudRenderer.ComputeLayout(300, 195, 300, 195, false, hideWorldChat: true);
        var layCompactChatOn = ModHudRenderer.ComputeLayout(300, 195, 300, 195, false, hideWorldChat: false);
        var layWide = ModHudRenderer.ComputeLayout(640, 380, 640, 380, false, hideWorldChat: true);
        var layBlack = ModHudRenderer.ComputeLayout(300, 195, 300, 195, true, hideWorldChat: true);
        check("PowerDrop.ResponsiveHudLayouts",
            layMicro.Tier == HudTier.Micro &&
            layCompactHidden.Tier == HudTier.Compact && layCompactHidden.X + layCompactHidden.W == 297 &&
            layCompactChatOn.X + layCompactChatOn.W == 258 &&
            layWide.Tier == HudTier.Wide && layWide.X >= 145 &&
            layBlack.X > 0 && layBlack.Y > 0);

        // Verify TilePathfinder crosses vertical wall safely
        int tmw = 40, tmh = 20;
        var types = new int[tmw * tmh];
        for (int x = 0; x < tmw; x++) types[19 * tmw + x] = TileMap.T_TOP | TileMap.T_SOLIDGROUND;
        for (int y = 6; y <= 18; y++) types[y * tmw + 20] = TileMap.T_SOLIDGROUND;
        int cx = 240, cy = 432;
        bool reached = false;
        for (int step = 0; step < 40; step++)
        {
            if (!TilePathfinder.TryComputeNextHop(tmw, tmh, types, cx, cy, 720, 432, 96, out int nx, out int ny, out bool done)) break;
            cx = nx; cy = ny;
            if (done) { reached = true; break; }
        }
        check("PowerDrop.TilePathfinderWall", reached);

        // Verify MapCapsule resolves home + picks shortcut without trapping into Cold
        var graph = new MapGraph(loadDefaultNroMaps: true);
        string[] tileNames = new string[111];
        tileNames[5] = "Đảo Kamê";
        tileNames[109] = "Rừng tuyết";
        int capIdx = MapCapsule.SelectBestCapsuleIndex(
            new[] { "Rừng tuyết", "Đảo Kamê" }, new[] { "Cold", "Trái đất" }, tileNames,
            0, curMapId: 21, goalMapId: 92, walkSteps: 10, graph, 1000, out int landMap);
        check("PowerDrop.MapCapsuleShortcut", capIdx == 1 && landMap == 5);

        // Verify MapRouter.GoTo(sameGoal) is idempotent and does not reset route/capsule state
        MapRouter.Instance.Cancel();
        bool g1 = MapRouter.Instance.GoTo(100);
        bool g2 = MapRouter.Instance.GoTo(100);
        bool idempOk = g1 && g2 && MapRouter.Instance.IsBusy && MapRouter.Instance.TargetMapId == 100;
        MapRouter.Instance.Cancel();
        check("PowerDrop.MapRouterGoToIdempotent", idempOk);

        // Verify TilePathfinder never returns (curX, curY) fixed point on T_TOP cell below start
        int tmw2 = 20, tmh2 = 20;
        var types2 = new int[tmw2 * tmh2];
        for (int x = 0; x < tmw2; x++) types2[16 * tmw2 + x] = TileMap.T_TOP;
        bool movedOk = !TilePathfinder.TryComputeNextHop(tmw2, tmh2, types2, 300, 384, 420, 420, 96, out int fx, out int fy, out _)
            || (fx != 300 || fy != 384);
        check("PowerDrop.TilePathfinderNoFixedPoint", movedOk);

        // Verify Invisible outfit detection (ID 449 ground truth + description/option fallback)
        var inv449 = new Item { template = new ItemTemplate(449, 5, 3, "Cải trang", "Cải trang thành Người Vô Hình", 0, 1500000, 3745, 0, false) };
        var invByDesc = new Item { template = new ItemTemplate(999, 5, 3, "Áo choàng", "Vô hình khi đứng yên", 0, 0, 0, 0, false) };
        var normalCt = new Item { template = new ItemTemplate(500, 5, 3, "Cải trang Goku", "Tăng 20% HP", 0, 0, 0, 0, false) };
        check("PowerDrop.InvisibleItemId449AndDesc",
            InvisibleOutfitHelper.IsInvisibleItem(inv449) &&
            InvisibleOutfitHelper.IsInvisibleItem(invByDesc) &&
            !InvisibleOutfitHelper.IsInvisibleItem(normalCt));

        // Verify MobSpotFinder picks midpoint of closest 2-mob cluster on same floor
        var mobPts = new List<(int x, int y)> { (100, 336), (600, 336), (720, 336), (760, 144) };
        bool spotOk = MobSpotFinder.ComputeBestMidpoint(mobPts, out int sx, out int sy) && sx == 660 && sy == 336;
        check("PowerDrop.MobSpotMidpointTwoMobs", spotOk);

        // Verify Pet revive matches negative owner charID (!= Boss cTypePk 5)
        check("PowerDrop.PetReviveNegativeCharId",
            PetReviveHelper.IsManagedVictimPet(-201, 0, party) &&
            !PetReviveHelper.IsManagedVictimPet(-201, 5, party) &&
            !PetReviveHelper.IsManagedVictimPet(201, 0, party));
    }
}

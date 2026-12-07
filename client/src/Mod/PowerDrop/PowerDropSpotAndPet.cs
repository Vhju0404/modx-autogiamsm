using System;
using System.Collections.Generic;
using Mod.Core;
using ModKit;

namespace Mod.PowerDrop;

/// <summary>
/// Tự nhận diện & mặc Cải trang Vô Hình (ID 449 "Cải trang thành Người Vô Hình" + fallback tên/mô tả/option).
/// </summary>
public sealed class InvisibleOutfitHelper
{
    public const int InvisibleTemplateId = 449;
    private long _lastEquipMs;
    private int _equipAttempts;
    private long _blockedUntilMs;

    public void OnMapLoaded()
    {
        _equipAttempts = 0;
        _blockedUntilMs = 0;
    }

    public void OnDisconnected()
    {
        _equipAttempts = 0;
        _blockedUntilMs = 0;
        _lastEquipMs = 0;
    }

    public static bool IsInvisibleItem(Item item)
    {
        if (item?.template == null) return false;
        if (item.template.id == InvisibleTemplateId) return true;
        if (item.template.type != 5) return false;

        string name = ModConfig.Fold(item.template.name ?? "");
        string desc = ModConfig.Fold(item.template.description ?? "");
        if (MatchesInvisibleText(name) || MatchesInvisibleText(desc)) return true;

        if (item.itemOption != null)
        {
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                string opt = ModConfig.Fold(item.itemOption[i]?.getOptionString() ?? "");
                if (MatchesInvisibleText(opt)) return true;
            }
        }
        return false;
    }

    public static bool MatchesInvisibleText(string folded)
    {
        if (string.IsNullOrEmpty(folded)) return false;
        return folded.Contains("vohinh", StringComparison.Ordinal)
            || folded.Contains("tanghinh", StringComparison.Ordinal)
            || folded.Contains("khongbiquai", StringComparison.Ordinal)
            || folded.Contains("quaikhongdanh", StringComparison.Ordinal);
    }

    public static bool IsWearingInvisible(global::Char me)
    {
        if (me?.arrItemBody == null) return false;
        for (int i = 0; i < me.arrItemBody.Length; i++)
            if (IsInvisibleItem(me.arrItemBody[i])) return true;
        return false;
    }

    public static int FindInvisibleBagIndex(global::Char me)
    {
        if (me?.arrItemBag == null) return -1;
        for (int i = 0; i < me.arrItemBag.Length; i++)
            if (IsInvisibleItem(me.arrItemBag[i])) return i;
        return -1;
    }

    public static bool HasAnyInvisible(global::Char me) => IsWearingInvisible(me) || FindInvisibleBagIndex(me) >= 0;

    /// <summary>
    /// Nếu chưa mặc và có Vô Hình trong túi, gửi getItem(4, idx) tối đa 3 lần (tránh lặp vô hạn nếu thiếu SM).
    /// Trả true nếu đang trong bước chờ mặc đồ.
    /// </summary>
    public bool TryEnsureWearing(global::Char me, long nowMs)
    {
        if (me == null || IsWearingInvisible(me)) { _equipAttempts = 0; return false; }
        if (nowMs < _blockedUntilMs) return false;
        int idx = FindInvisibleBagIndex(me);
        if (idx < 0) return false;
        if (_equipAttempts >= 3)
        {
            _blockedUntilMs = nowMs + 60000L;
            _equipAttempts = 0;
            return false;
        }
        if (nowMs - _lastEquipMs >= 3000L)
        {
            _lastEquipMs = nowMs;
            _equipAttempts++;
            Service.gI().getItem(4, (sbyte)idx);
        }
        return true;
    }
}

/// <summary>
/// Tự tìm điểm đứng tốt nhất nằm giữa 2 con quái thường cùng mặt đất để Acc Giảm SM ăn x2 quái cắn cùng lúc.
/// </summary>
public static class MobSpotFinder
{
    public static bool ComputeBestMidpoint(
        IReadOnlyList<(int x, int y)> mobs,
        out int spotX, out int spotY,
        int maxPairDistPx = 220, int maxYDiffPx = 48)
    {
        spotX = 0;
        spotY = 0;
        if (mobs == null || mobs.Count == 0) return false;
        if (mobs.Count == 1)
        {
            spotX = mobs[0].x;
            spotY = mobs[0].y;
            return true;
        }

        bool foundPair = false;
        int bestCluster = -1;
        int bestDist = int.MaxValue;
        int bestX = 0, bestY = 0;

        for (int i = 0; i < mobs.Count; i++)
        {
            for (int j = i + 1; j < mobs.Count; j++)
            {
                int dy = System.Math.Abs(mobs[i].y - mobs[j].y);
                if (dy > maxYDiffPx) continue;
                int dx = System.Math.Abs(mobs[i].x - mobs[j].x);
                if (dx > maxPairDistPx) continue;

                int mx = (mobs[i].x + mobs[j].x) / 2;
                int my = (mobs[i].y + mobs[j].y) / 2;
                int cluster = 0;
                for (int k = 0; k < mobs.Count; k++)
                {
                    if (System.Math.Abs(mobs[k].x - mx) <= 125 && System.Math.Abs(mobs[k].y - my) <= maxYDiffPx)
                        cluster++;
                }
                // Ưu tiên cụm nhiều quái nhất; hòa thì ưu tiên khoảng cách gọn (tránh 2 con chồng 0px nếu có cặp rõ hơn)
                int rankDist = dx < 12 ? (dx + 300) : dx;
                if (cluster > bestCluster || (cluster == bestCluster && rankDist < bestDist))
                {
                    bestCluster = cluster;
                    bestDist = rankDist;
                    bestX = mx;
                    bestY = my;
                    foundPair = true;
                }
            }
        }

        if (foundPair)
        {
            spotX = bestX;
            spotY = bestY;
            return true;
        }
        spotX = mobs[0].x;
        spotY = mobs[0].y;
        return true;
    }

    public static bool TryFindZoneSpot(out int spotX, out int spotY)
    {
        spotX = 0;
        spotY = 0;
        if (GameScr.vMob == null || GameScr.vMob.size() == 0) return false;

        var list = new List<(int x, int y)>(GameScr.vMob.size());
        for (int i = 0; i < GameScr.vMob.size(); i++)
        {
            if (GameScr.vMob.elementAt(i) is not Mob m) continue;
            if (m.templateId < 0 || m.levelBoss > 0) continue;
            int mx = m.xFirst > 0 ? m.xFirst : m.x;
            int my = m.yFirst > 0 ? m.yFirst : m.y;
            if (mx <= 0 || my <= 0) continue;
            list.Add((mx, my));
        }
        if (!ComputeBestMidpoint(list, out int rx, out int ry)) return false;
        spotX = System.Math.Clamp(rx, 24, System.Math.Max(24, TileMap.pxw - 24));
        spotY = GameOps.FindFloorY(spotX, ry);
        return true;
    }
}

/// <summary>
/// Hỗ trợ hồi sinh Đệ tử (charID = -ownerCharID, cTypePk != 5) và tự đặt Đệ tử về trạng thái Đi theo (0).
/// </summary>
public static class PetReviveHelper
{
    public static bool IsDeadChar(global::Char c)
        => c != null && (c.isDie || c.cHP <= 0 || c.statusMe == 14 || c.statusMe == 5);

    public static bool IsManagedVictimPet(int charId, int cTypePk, PartySyncState party)
        => charId < 0 && cTypePk != 5 && party != null && party.IsManagedVictim(-charId, "");

    public static global::Char FindMyPetInMap(global::Char me)
    {
        if (me == null || me.charID <= 0 || GameScr.vCharInMap == null) return null;
        int petId = -me.charID;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
        {
            if (GameScr.vCharInMap.elementAt(i) is global::Char c && c.charID == petId && c.cTypePk != 5)
                return c;
        }
        return null;
    }

    public static global::Char FindDeadReviveTarget(
        global::Char me, PartySyncState party, string reviveTarget, out bool isPet)
    {
        isPet = false;
        if (me == null || party == null || GameScr.vCharInMap == null) return null;
        string mode = (reviveTarget ?? "char").ToLowerInvariant();
        bool wantChar = mode != "pet";
        bool wantPet = mode == "pet" || mode == "both";

        global::Char deadPet = null;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
        {
            if (GameScr.vCharInMap.elementAt(i) is not global::Char c) continue;
            if (c.me || c.isCopy || c.charID == me.charID) continue;
            if (!IsDeadChar(c)) continue;

            if (wantChar && c.charID > 0 && party.IsManagedVictim(c.charID, c.cName))
            {
                isPet = false;
                return c;
            }
            if (wantPet && deadPet == null && IsManagedVictimPet(c.charID, c.cTypePk, party))
                deadPet = c;
        }

        if (deadPet != null)
        {
            isPet = true;
            return deadPet;
        }
        return null;
    }

    public static bool TryPickChickenLeg(long nowMs, ref long lastPickMs)
    {
        if (GameScr.vItemMap == null || nowMs - lastPickMs < 400L) return false;
        var me = global::Char.myCharz();
        for (int i = 0; i < GameScr.vItemMap.size(); i++)
        {
            if (GameScr.vItemMap.elementAt(i) is ItemMap im && im.template != null && im.template.id == 74)
            {
                lastPickMs = nowMs;
                if (me != null && (System.Math.Abs(me.cx - im.x) > 65 || System.Math.Abs(me.cy - im.y) > 65))
                    ZoneSafety.StepToGround(im.x, im.y);
                else
                    Service.gI().pickItem(im.itemMapID);
                return true;
            }
        }
        return false;
    }

    public static bool TryPickGold(global::Char me, long nowMs, ref long lastPickMs)
    {
        if (GameScr.vItemMap == null || nowMs - lastPickMs < 400L) return false;
        ItemMap best = null;
        long bestD2 = long.MaxValue;
        for (int i = 0; i < GameScr.vItemMap.size(); i++)
        {
            if (GameScr.vItemMap.elementAt(i) is not ItemMap it || it.template == null || it.status == 2) continue;
            if (!ZoneSafety.IsGoldItem(it.template)) continue;
            if (it.playerId != -1 && it.playerId != me.charID) continue;
            long dx = me.cx - it.x, dy = me.cy - it.y, d2 = dx * dx + dy * dy;
            if (d2 < bestD2) { bestD2 = d2; best = it; }
        }
        if (best == null) return false;
        lastPickMs = nowMs;
        if (System.Math.Abs(me.cx - best.x) > 65 || System.Math.Abs(me.cy - best.y) > 65)
            ZoneSafety.StepToGround(best.x, best.y);
        else
            Service.gI().pickItem(best.itemMapID);
        return true;
    }

    public static Mob FindNearestAliveMob(global::Char me)
    {
        if (GameScr.vMob == null) return null;
        Mob best = null;
        long bestD2 = long.MaxValue;
        for (int i = 0; i < GameScr.vMob.size(); i++)
        {
            if (GameScr.vMob.elementAt(i) is not Mob m || m.isDie || m.hp <= 0 || m.status == 0 || m.status == 1) continue;
            long dx = me.cx - m.x, dy = me.cy - m.y, d2 = dx * dx + dy * dy;
            if (d2 < bestD2) { bestD2 = d2; best = m; }
        }
        return best;
    }

    public static Skill FindHealSkill(global::Char me)
    {
        if (me == null) return null;
        return FindSkillByTemplate(me.vSkill, 7) ?? FindSkillByTemplate(me.vSkillFight, 7);
    }

    private static Skill FindSkillByTemplate(MyVector vec, int tplId)
    {
        if (vec == null) return null;
        for (int i = 0; i < vec.size(); i++)
            if (vec.elementAt(i) is Skill s && s.template != null && s.template.id == tplId) return s;
        return null;
    }

    public static bool EvaluateHealReady(global::Char me, Skill sk, long nowMs, out int cdLeftMs)
    {
        cdLeftMs = 0;
        if (me == null || sk?.template == null || sk.paintCanNotUseSkill || me.meDead || me.cHP <= 0) return false;
        long cd = System.Math.Max(1000L, (long)sk.coolDown + 250L);
        if (sk.lastTimeUseThisSkill > 0 && nowMs >= sk.lastTimeUseThisSkill)
        {
            long elapsed = nowMs - sk.lastTimeUseThisSkill;
            if (elapsed < cd) { cdLeftMs = (int)(cd - elapsed); return false; }
        }
        return me.cMP >= sk.manaUse;
    }

    public static void CastRevive(global::Char me, Skill sk, global::Char target, long nowMs, ref long lastMoveMs, ref long lastCastMs)
    {
        int rx = sk.dx > 48 ? sk.dx : 60, ry = sk.dy > 48 ? sk.dy : 60;
        if (System.Math.Abs(target.cx - me.cx) > rx || System.Math.Abs(target.cy - me.cy) > ry)
        {
            if (nowMs - lastMoveMs >= 220L)
            {
                lastMoveMs = nowMs;
                ZoneSafety.StepToGround(target.cx + (me.cx <= target.cx ? -24 : 24), target.cy);
            }
            return;
        }
        if (nowMs - lastCastMs < 800L) return;
        if (me.myskill != sk) { me.myskill = sk; Service.gI().selectSkill(sk.template.id); }
        me.charFocus = target;
        me.mobFocus = null;
        me.cdir = target.cx >= me.cx ? 1 : -1;
        var emptyMobs = new MyVector();
        var targets = new MyVector();
        targets.addElement(target);
        Service.gI().sendPlayerAttack(emptyMobs, targets, -1);
        sk.lastTimeUseThisSkill = nowMs;
        lastCastMs = nowMs;
    }

    public static void RunKepAntiAfk(string modeRaw, int standX, int standY, long nowMs, ref long lastAntiAfkMs, ref bool wiggleToggle)
    {
        string mode = (modeRaw ?? "wiggle").ToLowerInvariant();
        if (mode == "none") return;
        long interval = mode == "jump" ? 10000L : 12000L;
        if (nowMs - lastAntiAfkMs < interval) return;
        lastAntiAfkMs = nowMs;
        wiggleToggle = !wiggleToggle;
        if (mode == "jump") ZoneSafety.TeleToGround(standX, wiggleToggle ? System.Math.Max(24, standY - 36) : standY);
        else ZoneSafety.TeleToGround(System.Math.Max(24, standX + (wiggleToggle ? 8 : -8)), standY);
    }

    public static void ApplyRuntimeSettings(PowerDropConfig cfg, bool allowResize)
    {
        EcoMode targetEco = cfg.BlackScreen ? EcoMode.Blackout : (cfg.ReduceGfx ? EcoMode.Lite : EcoMode.Full);
        if (EcoRender.Mode != targetEco) EcoRender.Apply(targetEco);
        if (cfg.TargetFps >= 5) ModConfig.TargetFps = System.Math.Clamp(cfg.TargetFps, 5, 60);
        if (cfg.GameSpeed >= 1.0f) ModConfig.GameSpeed = System.Math.Clamp(cfg.GameSpeed, 1.0, 4.0);
        ModConfig.ShowHud = cfg.ShowHud;
        EcoRender.MaskCredentials = cfg.PrivacyMode;
        MapRouter.Instance.UseCapsule = cfg.UseCapsule;
        if (allowResize && cfg.WinW >= 120 && cfg.WinH >= 90)
            ModHost.Host?.ResizeWindow(cfg.WinW, cfg.WinH);
    }

    public static void UpdateHudMeta(PowerDropConfig cfg, PowerTracker tracker, bool lastHealReady, int lastHealCdMs)
    {
        if (cfg.IsKepRole)
        {
            if (cfg.IsHomeTeleMode) { ModHost.HudPillText = "KEP NEO"; ModHost.HudPillKind = 0; }
            else if (lastHealReady) { ModHost.HudPillText = "HS RDY"; ModHost.HudPillKind = 1; }
            else if (lastHealCdMs > 0) { ModHost.HudPillText = $"HS {(lastHealCdMs + 999) / 1000}s"; ModHost.HudPillKind = 2; }
            else { ModHost.HudPillText = "KEP"; ModHost.HudPillKind = 0; }
            return;
        }
        if (tracker.ReducedPower > 0)
        {
            ModHost.HudPillText = "-" + ModHudRenderer.FormatCompact(tracker.ReducedPower);
            ModHost.HudPillKind = 1;
        }
        else
        {
            ModHost.HudPillText = cfg.IsHomeTeleMode ? "YARDAT" : "GIAM SM";
            ModHost.HudPillKind = 0;
        }
    }
}

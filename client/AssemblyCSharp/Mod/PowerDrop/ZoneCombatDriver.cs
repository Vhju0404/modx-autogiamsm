using System;

namespace AutoGiamSM.ClientMod
{
    internal sealed class ZoneCombatDriver
    {
        private readonly ZoneSelector _zoneSelector = new ZoneSelector();
        private long _lastZoneScanMs;
        private long _lastZoneChangedMs;
        private long _lastZoneSwitchSentMs;
        private int _pendingTargetZone = -1;
        private bool _awaitingZoneData;

        private long _lastFlagRequestMs;
        private long _lastAttackSentMs;
        private long _lastApproachMoveMs;
        private long _lastReturnTownMs;
        private long _lastChickenPickMs;

        private readonly SelfAttackStallTracker _stallTracker = new SelfAttackStallTracker();

        public void ResetTransient()
        {
            _awaitingZoneData = false;
            _pendingTargetZone = -1;
            _stallTracker.Reset();
        }

        public void ClearZoneBlacklist()
        {
            _zoneSelector.ClearBlacklist();
        }

        public void OnMapLoaded(long nowMs)
        {
            _pendingTargetZone = -1;
            _awaitingZoneData = false;
            _lastZoneChangedMs = nowMs;
            _stallTracker.Reset();
        }

        public void BlacklistPendingZone(long nowMs)
        {
            if (_pendingTargetZone >= 0)
            {
                _zoneSelector.BlacklistZone(_pendingTargetZone, nowMs);
                _pendingTargetZone = -1;
            }
        }

        public void BlacklistZone(int zoneId, long nowMs, long durationMs)
        {
            if (zoneId >= 0)
            {
                _zoneSelector.BlacklistZone(zoneId, nowMs, durationMs);
            }
        }

        public void RequestBlackFlag(Char me, long nowMs)
        {
            if (me == null) return;
            if (CombatDecisionBrain.CanRequestBlackFlag(me.cFlag, nowMs, _lastFlagRequestMs))
            {
                _lastFlagRequestMs = nowMs;
                Service.gI().getFlag(1, (sbyte)CombatDecisionBrain.BlackFlagId);
            }
        }

        public int CountOtherPlayers(Char me)
        {
            if (GameScr.vCharInMap == null) return 0;
            int myId = me != null ? me.charID : 0;
            int count = 0;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c == null) continue;
                if (c.me || c.charID <= 0) continue;
                if (myId > 0 && c.charID == -myId) continue;
                if (c.isCopy || c.cTypePk == 5 || c.IsPetOrMiniPet) continue;
                if (c.cName != null && (c.cName.StartsWith("$") || c.cName.StartsWith("#"))) continue;
                count++;
            }
            return count;
        }

        public bool ShouldSwitchZone(int otherPlayers, int maxOtherPlayers, long nowMs)
        {
            if (_pendingTargetZone >= 0)
            {
                if (TileMap.zoneID == _pendingTargetZone)
                {
                    _pendingTargetZone = -1;
                    _lastZoneChangedMs = nowMs;
                    _stallTracker.Reset();
                }
                else if ((nowMs - _lastZoneSwitchSentMs) >= 2500L)
                {
                    _zoneSelector.BlacklistZone(_pendingTargetZone, nowMs);
                    _pendingTargetZone = -1;
                }
            }

            return ZoneSelector.ShouldSwitchZone(
                otherPlayers, maxOtherPlayers, nowMs, _lastZoneChangedMs);
        }

        public void RequestZoneScan(bool force, long nowMs)
        {
            if (_awaitingZoneData && !force && (nowMs - _lastZoneScanMs) < 2500L)
            {
                return;
            }
            if (!force && (nowMs - _lastZoneScanMs) < 1600L)
            {
                return;
            }

            _awaitingZoneData = true;
            _lastZoneScanMs = nowMs;
            Service.gI().openUIZone();
        }

        public void OnZoneDataReceived(long nowMs)
        {
            bool wasAutomatedScan = _awaitingZoneData;
            _awaitingZoneData = false;
            if (wasAutomatedScan && GameCanvas.panel != null && GameCanvas.panel.isShow && GameCanvas.panel.type == Panel.TYPE_ZONE)
            {
                GameCanvas.panel.hideNow();
            }

            GameScr gs = GameScr.gI();
            if (gs == null || gs.zones == null || gs.numPlayer == null || gs.maxPlayer == null)
            {
                return;
            }

            if (!ModConfig.AutoEnabled || !wasAutomatedScan)
            {
                return;
            }

            ZoneSelectionResult best = _zoneSelector.SelectBestZone(
                gs.zones, gs.numPlayer, gs.maxPlayer, TileMap.zoneID, nowMs);

            if (best.Found)
            {
                _pendingTargetZone = best.ZoneId;
                _lastZoneSwitchSentMs = nowMs;
                Service.gI().requestChangeZone(best.ZoneId, -1);
                ModBridge.SendLog("INFO", "Đổi sang khu " + best.ZoneId + " (" + best.NumPlayers + "/" + best.MaxPlayers + ").");
            }
        }

        public bool HasChickenLegAtHome()
        {
            if (GameScr.vItemMap == null) return false;
            for (int i = 0; i < GameScr.vItemMap.size(); i++)
            {
                ItemMap im = GameScr.vItemMap.elementAt(i) as ItemMap;
                if (im != null && im.template != null && im.template.id == 74)
                {
                    return true;
                }
            }
            return false;
        }

        public void TryPickChickenLeg(long nowMs)
        {
            if (!ModConfig.EatChickenAtHome) return;
            TryPickChickenLegForce(nowMs);
        }

        public void TryPickChickenLegForce(long nowMs)
        {
            if (GameScr.vItemMap == null) return;
            if ((nowMs - _lastChickenPickMs) < 600L) return;

            for (int i = 0; i < GameScr.vItemMap.size(); i++)
            {
                ItemMap im = GameScr.vItemMap.elementAt(i) as ItemMap;
                if (im != null && im.template != null && im.template.id == 74)
                {
                    _lastChickenPickMs = nowMs;
                    FutureNavigator.TeleTo(im.x, FutureNavigator.FindGroundY(im.x, im.y));
                    Service.gI().pickItem(im.itemMapID);
                    return;
                }
            }
        }

        public void DriveReturnTown(long nowMs)
        {
            if ((nowMs - _lastReturnTownMs) < 500L) return;
            _lastReturnTownMs = nowMs;
            GameCanvas.endDlg();
            Service.gI().returnTownFromDead();
        }

        public CombatDecision EvaluateCombat(Char me, long nowMs, out bool selfAttackStalled)
        {
            SkillSnapshot[] skills = BuildSkillSnapshots(me);
            MobSnapshot[] mobs = BuildMobSnapshots();

            bool isDead = me == null || me.meDead || me.cHP <= 0 || me.statusMe == 5;
            int hp = me != null ? me.cHP : 0;
            selfAttackStalled = _stallTracker.UpdatePreDecision(hp, isDead, nowMs);

            int px = me != null ? me.cx : 0;
            int py = me != null ? me.cy : 0;
            int mp = me != null ? me.cMP : 0;
            int mpFull = me != null ? me.cMPFull : 0;
            int flag = me != null ? me.cFlag : 0;

            CombatDecision decision = CombatDecisionBrain.DecideCombat(
                flag, mp, mpFull, skills, mobs, px, py, nowMs, selfAttackStalled);

            _stallTracker.RecordPostDecision(decision.Action, hp, nowMs);
            return decision;
        }

        public void ExecuteCombat(Char me, CombatDecision decision, long nowMs)
        {
            if (me == null || decision == null) return;

            if (decision.Action == CombatActionKind.RequestBlackFlag)
            {
                if (CombatDecisionBrain.CanRequestBlackFlag(me.cFlag, nowMs, _lastFlagRequestMs))
                {
                    _lastFlagRequestMs = nowMs;
                    Service.gI().getFlag(1, (sbyte)CombatDecisionBrain.BlackFlagId);
                }
                return;
            }

            if (decision.Action == CombatActionKind.SelfAttack)
            {
                if ((nowMs - _lastAttackSentMs) < 350L) return;
                Skill skill = FindSkillByTemplateId(me, decision.SkillTemplateId);
                if (skill == null) return;

                _lastAttackSentMs = nowMs;
                if (me.myskill == null || me.myskill.template == null || me.myskill.template.id != skill.template.id)
                {
                    Service.gI().selectSkill(skill.template.id);
                    me.myskill = skill;
                }
                skill.lastTimeUseThisSkill = nowMs;

                MyVector emptyMobs = new MyVector();
                MyVector selfChars = new MyVector();
                selfChars.addElement(me);
                Service.gI().sendPlayerAttack(emptyMobs, selfChars, 2);
                return;
            }

            if (decision.Action == CombatActionKind.BaitXenCon && decision.TargetMobId >= 0)
            {
                if (!decision.IsWithinApproachRange && (nowMs - _lastApproachMoveMs) >= 350L)
                {
                    _lastApproachMoveMs = nowMs;
                    FutureNavigator.TeleTo(
                        decision.TargetX,
                        FutureNavigator.FindGroundY(decision.TargetX, decision.TargetY));
                }
            }
        }

        public void NudgeTowardXenCon(Char me)
        {
            if (me == null) return;
            MobSnapshot target = CombatDecisionBrain.FindNearestXenCon(BuildMobSnapshots(), me.cx, me.cy);
            if (target != null)
            {
                FutureNavigator.TeleTo(target.X, FutureNavigator.FindGroundY(target.X, target.Y));
            }
        }

        private static SkillSnapshot[] BuildSkillSnapshots(Char me)
        {
            if (me == null) return new SkillSnapshot[0];
            MyVector vec = (me.vSkillFight != null && me.vSkillFight.size() > 0) ? me.vSkillFight : me.vSkill;
            if (vec == null || vec.size() == 0) return new SkillSnapshot[0];

            SkillSnapshot[] arr = new SkillSnapshot[vec.size()];
            for (int i = 0; i < vec.size(); i++)
            {
                Skill s = vec.elementAt(i) as Skill;
                if (s == null || s.template == null) continue;
                arr[i] = new SkillSnapshot
                {
                    TemplateId = s.template.id,
                    TemplateType = s.template.type,
                    MaxPoint = s.template.maxPoint,
                    Point = s.point,
                    ManaUseType = s.template.manaUseType,
                    ManaUse = s.manaUse,
                    CoolDownMs = s.coolDown,
                    LastUsedMs = s.lastTimeUseThisSkill,
                    PaintCanNotUseSkill = s.paintCanNotUseSkill
                };
            }
            return arr;
        }

        private static MobSnapshot[] BuildMobSnapshots()
        {
            if (GameScr.vMob == null || GameScr.vMob.size() == 0) return new MobSnapshot[0];
            MobSnapshot[] arr = new MobSnapshot[GameScr.vMob.size()];
            for (int i = 0; i < GameScr.vMob.size(); i++)
            {
                Mob m = GameScr.vMob.elementAt(i) as Mob;
                if (m == null) continue;
                MobTemplate tpl = m.getTemplate();
                arr[i] = new MobSnapshot
                {
                    MobId = m.mobId,
                    Name = tpl != null && tpl.name != null ? tpl.name : (m.mobName ?? string.Empty),
                    Hp = m.hp,
                    MaxHp = m.maxHp,
                    Status = m.status,
                    IsMobMe = m.isMobMe,
                    X = m.x,
                    Y = m.y
                };
            }
            return arr;
        }

        private static Skill FindSkillByTemplateId(Char me, int templateId)
        {
            MyVector vec = (me.vSkillFight != null && me.vSkillFight.size() > 0) ? me.vSkillFight : me.vSkill;
            if (vec == null) return null;
            for (int i = 0; i < vec.size(); i++)
            {
                Skill s = vec.elementAt(i) as Skill;
                if (s != null && s.template != null && s.template.id == templateId)
                {
                    return s;
                }
            }
            return null;
        }
    }
}

using System;

namespace AutoGiamSM.ClientMod
{
    internal sealed class KepHealerDriver
    {
        private const int HealSkillId = 7;
        private const long ZoneSwitchRetryMs = 2200L;
        private const long HealBeanCooldownMs = 3500L;
        private const long MoveCooldownMs = 1500L;
        private const long StandaloneDeadWaitMs = 4000L;
        private const long WallBackoffMs = 25000L;

        private readonly FutureNavigator _navigator;
        private readonly ZoneCombatDriver _zoneDriver;
        private readonly PartySyncState _party;
        private readonly YardatHelper _yardat;

        private long _lastZoneSwitchMs;
        private long _lastBeanMs;
        private long _lastMoveMs;
        private long _lastCastMs;
        private long _lastAntiAfkMs;
        private long _victimDeadSeenSinceMs;
        private bool _wiggleToggle;
        private bool _returningFromRevive;
        private int _anchorX;
        private int _anchorY;
        private int _jitterMs;
        private int _moveFailStreak;
        private long _movePausedUntilMs;
        private int _lastConfiguredX = -1;
        private int _lastConfiguredY = -1;
        private long _bossDodgeUntilMs;
        private string _bossDodgeThreat = string.Empty;

        public bool LastHealReady { get; private set; }
        public int LastHealCdMs { get; private set; }

        public KepHealerDriver(FutureNavigator navigator, ZoneCombatDriver zoneDriver, PartySyncState party, YardatHelper yardat)
        {
            _navigator = navigator;
            _zoneDriver = zoneDriver;
            _party = party;
            _yardat = yardat;
            int h = (ModConfig.AccountId ?? "kep").GetHashCode();
            _jitterMs = (System.Math.Abs(h) % 5) * 1000;
        }

        public void OnMapLoaded(long nowMs)
        {
            _lastZoneSwitchMs = 0;
            _returningFromRevive = false;
            _victimDeadSeenSinceMs = 0;
            _anchorX = 0;
            _anchorY = 0;
            _moveFailStreak = 0;
            _movePausedUntilMs = 0;
        }

        public void OnConfigUpdated()
        {
            if (_lastConfiguredX != ModConfig.KepX || _lastConfiguredY != ModConfig.KepY)
            {
                _lastConfiguredX = ModConfig.KepX;
                _lastConfiguredY = ModConfig.KepY;
                _moveFailStreak = 0;
                _movePausedUntilMs = 0;
            }
        }

        public void OnDisconnected()
        {
            _lastZoneSwitchMs = 0;
            _returningFromRevive = false;
            _victimDeadSeenSinceMs = 0;
            _moveFailStreak = 0;
            _movePausedUntilMs = 0;
            _bossDodgeUntilMs = 0;
            _bossDodgeThreat = string.Empty;
            LastHealReady = false;
            LastHealCdMs = 0;
        }

        public FsmOutput Tick(Char me, bool inGame, bool hasCaptcha, long nowMs)
        {
            FsmOutput outVal = new FsmOutput();
            LastHealReady = false;
            LastHealCdMs = 0;

            if (!inGame || me == null)
            {
                SetState(outVal, PowerDropState.Idle, "IDLE", "Cho", "Acc Kẹp: Chờ vào game...");
                return outVal;
            }

            if (hasCaptcha)
            {
                SetState(outVal, PowerDropState.Paused, "CAPTCHA_PAUSED", "Captcha", "Phát hiện CAPTCHA — tạm dừng chờ xử lý thủ công");
                return outVal;
            }

            if (!ModConfig.AutoEnabled)
            {
                SetState(outVal, PowerDropState.Idle, "IDLE", "Tat", "Acc Kẹp (Tạm dừng)");
                return outVal;
            }

            if (Char.isLoadingMap || Char.ischangingMap || me.isTeleport || Controller.isStopReadMessage)
            {
                SetState(outVal, PowerDropState.TravelFuture, "KEP_TRAVEL", "Di map", "Acc Kẹp: Đang chuyển map/khu...");
                return outVal;
            }

            // P1: Nếu Acc Kẹp chết -> về nhà hồi phục rồi goback
            if (me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14)
            {
                _zoneDriver.DriveReturnTown(nowMs);
                SetState(outVal, PowerDropState.ReturningHome, "KEP_RETURN_HOME", "Ve nha", "Acc Kẹp: Bị chết — đang về nhà hồi phục goback...");
                return outVal;
            }

            if (FutureMapGraph.IsHomeMap(TileMap.mapID) &&
                (me.cHP < me.cHPFull || me.cMP < me.cMPFull) &&
                _zoneDriver.HasChickenLegAtHome())
            {
                _zoneDriver.TryPickChickenLegForce(nowMs);
                SetState(outVal, PowerDropState.ReturningHome, "KEP_HEAL", "Hoi phuc", "Acc Kẹp: Đang ăn đùi gà hồi phục tại nhà...");
                return outVal;
            }

            if (ModConfig.KepAutoEatBean)
            {
                TryEatBeanIfNeeded(me, nowMs);
            }
            PowerDropSafety.TickKepClanBean(me, nowMs);

            int destMap = FutureMapGraph.IsKnownMap(ModConfig.TargetMapId) ? ModConfig.TargetMapId : 92;
            int destZone = ModConfig.TargetZoneId >= 0 ? ModConfig.TargetZoneId : 0;

            // P1.5: Né Boss / PK thù địch tại khu cố định (tạm sang khu bên cạnh 40s rồi tự quay lại)
            if (ModConfig.BossDodgeEnabled && TileMap.mapID == destMap)
            {
                if (TileMap.zoneID == destZone)
                {
                    string threat;
                    if (PowerDropSafety.DetectZoneThreat(me, _party, out threat))
                    {
                        _bossDodgeUntilMs = nowMs + 40000L;
                        _bossDodgeThreat = threat;
                        int safeZone = destZone == 14 ? 13 : (destZone + 1);
                        if ((nowMs - _lastZoneSwitchMs) >= ZoneSwitchRetryMs)
                        {
                            _lastZoneSwitchMs = nowMs;
                            Service.gI().requestChangeZone(safeZone, -1);
                            ModBridge.SendLog("WARN", "Acc Kẹp phát hiện " + threat + " ở K" + destZone + " → tạm né sang K" + safeZone + " (40s).");
                        }
                        SetState(outVal, PowerDropState.SelectingZone, "BOSS_DODGE", "Ne Boss", "Acc Kẹp: Phát hiện " + threat + " — tạm né sang K" + safeZone + "...");
                        return outVal;
                    }
                }
                else if (nowMs < _bossDodgeUntilMs)
                {
                    int rem = (int)((_bossDodgeUntilMs - nowMs + 999L) / 1000L);
                    SetState(outVal, PowerDropState.Paused, "BOSS_DODGE", "Ne " + rem + "s", "Acc Kẹp: Đang né " + _bossDodgeThreat + " (" + rem + "s)...");
                    return outVal;
                }
            }

            // P2: Goback tới đúng Map & Khu chỉ định
            if (TileMap.mapID != destMap || TileMap.zoneID != destZone)
            {
                if (ModConfig.KepUseYardat && _party.HasAnchorInTargetZone(destMap, destZone))
                {
                    if (_yardat.TryTeleportToAnchor(me, _party.AnchorCharId, nowMs))
                    {
                        SetState(outVal, PowerDropState.TravelFuture, "KEP_YARDAT", "Yardat", "Acc Kẹp: Đang tele Yardat sang M" + destMap + " K" + destZone + "...");
                        return outVal;
                    }
                }

                if (TileMap.mapID != destMap)
                {
                    _navigator.StepToward(destMap, ModConfig.UseCapsule, ModConfig.MapDelayMs, nowMs);
                    SetState(outVal, PowerDropState.TravelFuture, "KEP_TRAVEL", "Di M" + destMap, "Acc Kẹp: Đang goback tới M" + destMap + "...");
                    return outVal;
                }

                if ((nowMs - _lastZoneSwitchMs) >= ZoneSwitchRetryMs)
                {
                    _lastZoneSwitchMs = nowMs;
                    Service.gI().requestChangeZone(destZone, -1);
                }
                SetState(outVal, PowerDropState.SelectingZone, "KEP_ZONE", "Vao K" + destZone, "Acc Kẹp: Đang vào khu K" + destZone + "...");
                return outVal;
            }

            // Đã ở đúng Map & Khu chỉ định!
            if (ModConfig.KepUseYardat && _party.AnchorCharId > 0 && _party.AnchorCharId != me.charID)
            {
                _yardat.EnsureFriendedInZone(_party.AnchorCharId, nowMs);
            }

            int standX = ModConfig.KepX > 0 ? ModConfig.KepX : (_anchorX > 0 ? _anchorX : me.cx);
            int standY = ModConfig.KepY > 0 ? FutureNavigator.FindGroundY(standX, ModConfig.KepY) : (_anchorY > 0 ? _anchorY : FutureNavigator.FindGroundY(standX, me.cy));
            if (_anchorX <= 0) { _anchorX = standX; _anchorY = standY; }

            // Đánh giá skill Trị thương (ID 7)
            Skill healSkill = FindHealSkill(me);
            int cdLeftMs;
            bool healReady = EvaluateHealReady(me, healSkill, nowMs, out cdLeftMs);
            LastHealReady = healReady;
            LastHealCdMs = cdLeftMs;

            // P3: Hồi sinh tuần tự (chỉ khi ở chế độ Kẹp Namek hồi sinh tại chỗ)
            if (!ModConfig.IsHomeTeleMode)
            {
                Char deadVictim = FindDeadVictimInZone(me);
                if (deadVictim != null)
                {
                    if (_victimDeadSeenSinceMs == 0) _victimDeadSeenSinceMs = nowMs;
                }
                else
                {
                    _victimDeadSeenSinceMs = 0;
                    _returningFromRevive = false;
                }

                bool assignedToMe = _party.IsAssignedReviver(ModConfig.AccountId);
                bool standaloneFallback = deadVictim != null &&
                                          string.IsNullOrEmpty(_party.ReviveAssigneeId) &&
                                          _victimDeadSeenSinceMs > 0 &&
                                          (nowMs - _victimDeadSeenSinceMs) >= StandaloneDeadWaitMs;

                if (deadVictim != null && healReady && (assignedToMe || standaloneFallback))
                {
                    if (TryCastRevive(me, healSkill, deadVictim, nowMs))
                    {
                        _returningFromRevive = true;
                        SetState(outVal, PowerDropState.Suicide, "KEP_REVIVING", "Hoi sinh", "Acc Kẹp: Đang hồi sinh " + SafeName(deadVictim) + "...");
                        return outVal;
                    }
                }
            }

            // P4: Quay về vị trí đứng kẹp (KepX, KepY) — có chống lag kẹt tường Anti-Rubberband!
            int dxStand = System.Math.Abs(me.cx - standX);
            int dyStand = System.Math.Abs(me.cy - standY);
            if ((_returningFromRevive || ModConfig.KepX > 0) && (dxStand > 32 || dyStand > 48) && nowMs >= _movePausedUntilMs)
            {
                if (nowMs - _lastMoveMs >= MoveCooldownMs)
                {
                    _lastMoveMs = nowMs;
                    _moveFailStreak++;
                    if (_moveFailStreak > 3)
                    {
                        _moveFailStreak = 0;
                        _movePausedUntilMs = nowMs + WallBackoffMs;
                        _anchorX = me.cx;
                        _anchorY = me.cy;
                        ModBridge.SendLog("WARN", "Tọa độ Kẹp (" + standX + "," + standY + ") bị kẹt tường tại M" + TileMap.mapID + " — tạm giữ vị trí hiện tại, hãy bấm 'Lấy TĐ Kẹp' lại!");
                    }
                    else
                    {
                        FutureNavigator.TeleTo(standX, standY);
                    }
                }
                SetState(outVal, PowerDropState.SelectingZone, "KEP_MOVE", "Ve vi tri", "Acc Kẹp: Đang về vị trí (" + standX + "," + standY + ")...");
                return outVal;
            }
            if (dxStand <= 32 && dyStand <= 48)
            {
                _moveFailStreak = 0;
                _returningFromRevive = false;
            }

            // P5: Anti-AFK (nhích qua nhích lại / nhảy lên xuống chống MKN)
            int afkX = nowMs < _movePausedUntilMs ? me.cx : standX;
            int afkY = nowMs < _movePausedUntilMs ? me.cy : standY;
            RunAntiAfk(me, afkX, afkY, nowMs);

            if (ModConfig.IsHomeTeleMode)
            {
                SetState(outVal, PowerDropState.Idle, "KEP_STANDBY", "Mo neo", "Acc Kẹp: Đứng giữ khu K" + destZone + " (Mỏ neo Yardat)");
            }
            else if (healSkill == null)
            {
                SetState(outVal, PowerDropState.Idle, "KEP_STANDBY", "Thieu Sk7", "Acc Kẹp: Giữ khu K" + destZone + " (Chưa có Trị thương)");
            }
            else if (!healReady && cdLeftMs > 0)
            {
                int sec = (cdLeftMs + 999) / 1000;
                SetState(outVal, PowerDropState.Idle, "KEP_COOLDOWN", "CD " + sec + "s", "Acc Kẹp: Hồi chiêu Trị thương (" + sec + "s)...");
            }
            else if (!healReady)
            {
                SetState(outVal, PowerDropState.Idle, "KEP_COOLDOWN", "Thieu KI", "Acc Kẹp: Thiếu KI cho Trị thương...");
            }
            else
            {
                SetState(outVal, PowerDropState.Idle, "KEP_STANDBY", "Truc HS", "Acc Kẹp: Sẵn sàng hồi sinh (K" + destZone + ")");
            }
            return outVal;
        }

        private bool TryCastRevive(Char me, Skill sk, Char victim, long nowMs)
        {
            if (me == null || sk == null || victim == null) return false;

            int rangeX = sk.dx > 48 ? sk.dx : 60;
            int rangeY = sk.dy > 48 ? sk.dy : 60;
            if (System.Math.Abs(victim.cx - me.cx) > rangeX || System.Math.Abs(victim.cy - me.cy) > rangeY)
            {
                if (nowMs - _lastMoveMs >= 600L)
                {
                    _lastMoveMs = nowMs;
                    int tx = victim.cx + (me.cx <= victim.cx ? -24 : 24);
                    int ty = FutureNavigator.FindGroundY(tx, victim.cy);
                    FutureNavigator.TeleTo(tx, ty);
                }
                return true;
            }

            if (nowMs - _lastCastMs < 800L) return true;

            if (me.myskill != sk)
            {
                me.myskill = sk;
                Service.gI().selectSkill(sk.template.id);
            }
            me.charFocus = victim;
            me.mobFocus = null;
            me.cdir = victim.cx >= me.cx ? 1 : -1;

            MyVector emptyMobs = new MyVector();
            MyVector targetChars = new MyVector();
            targetChars.addElement(victim);
            Service.gI().sendPlayerAttack(emptyMobs, targetChars, -1);

            sk.lastTimeUseThisSkill = nowMs;
            _lastCastMs = nowMs;
            return true;
        }

        private void RunAntiAfk(Char me, int standX, int standY, long nowMs)
        {
            string mode = ModConfig.KepAntiAfkMode ?? "wiggle";
            if (mode == "none") return;
            if (me.isCharge || (GameCanvas.panel != null && GameCanvas.panel.isShow)) return;

            long interval = (mode == "jump" ? 10000L : 12000L) + _jitterMs;
            if (nowMs - _lastAntiAfkMs < interval) return;
            _lastAntiAfkMs = nowMs;
            _wiggleToggle = !_wiggleToggle;

            int groundY = standY > 24 ? standY : FutureNavigator.FindGroundY(standX, me.cy);
            if (groundY <= 24) groundY = me.cy;

            me.currentMovePoint = null;
            if (me.vMovePoints != null) me.vMovePoints.removeAllElements();
            me.cvx = 0;
            me.cvy = 0;

            if (mode == "jump")
            {
                me.cx = standX;
                me.cy = _wiggleToggle ? System.Math.Max(24, groundY - 36) : groundY;
            }
            else
            {
                int offset = _wiggleToggle ? 8 : -8;
                int nx = standX + offset;
                if (nx < 24) nx = 24;
                if (TileMap.pxw > 48 && nx > TileMap.pxw - 24) nx = TileMap.pxw - 24;
                me.cx = nx;
                me.cy = groundY;
                me.cdir = _wiggleToggle ? 1 : -1;
            }
            Service.gI().charMove();
        }

        private Char FindDeadVictimInZone(Char me)
        {
            if (GameScr.vCharInMap == null) return null;
            int myId = me != null ? me.charID : 0;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c == null || c.me || c.charID <= 0 || c.charID == myId) continue;
                if (c.isCopy || c.IsPetOrMiniPet) continue;
                if (!_party.IsManagedVictim(c.charID, c.cName)) continue;
                if (c.isDie || c.cHP <= 0 || c.statusMe == 14 || c.statusMe == 5) return c;
            }
            return null;
        }

        public static Skill FindHealSkill(Char me)
        {
            if (me == null) return null;
            Skill found = FindSkillInVector(me.vSkill, HealSkillId);
            if (found != null) return found;
            return FindSkillInVector(me.vSkillFight, HealSkillId);
        }

        private static Skill FindSkillInVector(MyVector vec, int skillId)
        {
            if (vec == null) return null;
            for (int i = 0; i < vec.size(); i++)
            {
                Skill s = vec.elementAt(i) as Skill;
                if (s != null && s.template != null && s.template.id == skillId)
                {
                    if (s.template.maxPoint > 0 && s.point <= 0) continue;
                    return s;
                }
            }
            return null;
        }

        public static bool EvaluateHealReady(Char me, Skill sk, long nowMs, out int cdLeftMs)
        {
            cdLeftMs = 0;
            if (me == null || sk == null || sk.template == null || sk.paintCanNotUseSkill) return false;
            if (me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14) return false;

            long cd = System.Math.Max(1000L, (long)sk.coolDown + 250L);
            if (sk.lastTimeUseThisSkill > 0 && nowMs >= sk.lastTimeUseThisSkill)
            {
                long elapsed = nowMs - sk.lastTimeUseThisSkill;
                if (elapsed < cd)
                {
                    cdLeftMs = (int)(cd - elapsed);
                    return false;
                }
            }
            int cost = CombatDecisionBrain.ComputeManaCost(sk.template.manaUseType, sk.manaUse, me.cMPFull);
            if (me.cMP < cost) return false;
            return true;
        }

        private void TryEatBeanIfNeeded(Char me, long nowMs)
        {
            if (me == null || me.cHPFull <= 0 || me.cMPFull <= 0) return;
            bool lowHp = me.cHP <= (me.cHPFull * 25 / 100);
            bool lowMp = me.cMP <= (me.cMPFull * 25 / 100);
            if ((lowHp || lowMp) && (nowMs - _lastBeanMs) >= HealBeanCooldownMs && GameScr.gI() != null)
            {
                _lastBeanMs = nowMs;
                GameScr.gI().doUseHP();
            }
        }

        private static string SafeName(Char c)
        {
            return (c != null && !string.IsNullOrEmpty(c.cName)) ? c.cName : ("ID " + (c != null ? c.charID : 0));
        }

        private static void SetState(FsmOutput outVal, PowerDropState state, string code, string shortLabel, string text)
        {
            outVal.State = state;
            outVal.StateName = state.ToString();
            outVal.StatusCode = code;
            outVal.StateShortLabel = shortLabel;
            outVal.StatusText = text;
        }
    }
}

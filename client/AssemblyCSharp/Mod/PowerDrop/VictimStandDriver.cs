using System;

namespace AutoGiamSM.ClientMod
{
    internal sealed class VictimStandDriver
    {
        private const long ZoneSwitchRetryMs = 2200L;
        private const long MoveCooldownMs = 1500L;
        private const long IdleHugAfterMs = 2500L;
        private const long HugMobCooldownMs = 2000L;
        private const long PickGoldCooldownMs = 450L;
        private const long WallBackoffMs = 25000L;

        private readonly FutureNavigator _navigator;
        private readonly ZoneCombatDriver _zoneDriver;
        private readonly PartySyncState _party;
        private readonly YardatHelper _yardat;

        private long _lastZoneSwitchMs;
        private long _lastMoveMs;
        private long _lastHugMs;
        private long _lastPickMs;
        private long _aliveNoHitSinceMs;
        private int _lastAliveHp = -1;
        private int _moveFailStreak;
        private long _movePausedUntilMs;
        private int _lastConfiguredX = -1;
        private int _lastConfiguredY = -1;
        private long _deadInZoneSinceMs;

        public VictimStandDriver(FutureNavigator navigator, ZoneCombatDriver zoneDriver, PartySyncState party, YardatHelper yardat)
        {
            _navigator = navigator;
            _zoneDriver = zoneDriver;
            _party = party;
            _yardat = yardat;
        }

        public void OnMapLoaded()
        {
            _lastZoneSwitchMs = 0;
            _aliveNoHitSinceMs = 0;
            _lastAliveHp = -1;
            _moveFailStreak = 0;
            _movePausedUntilMs = 0;
            _deadInZoneSinceMs = 0;
        }

        public void OnConfigUpdated()
        {
            if (_lastConfiguredX != ModConfig.VictimX || _lastConfiguredY != ModConfig.VictimY)
            {
                _lastConfiguredX = ModConfig.VictimX;
                _lastConfiguredY = ModConfig.VictimY;
                _moveFailStreak = 0;
                _movePausedUntilMs = 0;
            }
        }

        public void OnDisconnected()
        {
            _lastZoneSwitchMs = 0;
            _aliveNoHitSinceMs = 0;
            _lastAliveHp = -1;
            _moveFailStreak = 0;
            _movePausedUntilMs = 0;
            _deadInZoneSinceMs = 0;
        }

        public FsmOutput Tick(Char me, bool inGame, bool hasCaptcha, bool targetReached, long nowMs)
        {
            FsmOutput outVal = new FsmOutput();

            if (!inGame || me == null)
            {
                SetState(outVal, PowerDropState.Idle, "IDLE", "Cho", "Chờ vào game...");
                return outVal;
            }

            if (hasCaptcha)
            {
                SetState(outVal, PowerDropState.Paused, "CAPTCHA_PAUSED", "Captcha", "Phát hiện CAPTCHA — tạm dừng chờ xử lý thủ công");
                return outVal;
            }

            if (targetReached)
            {
                outVal.ShouldStopAuto = true;
                SetState(outVal, PowerDropState.TargetReached, "TARGET_REACHED", "Dat moc", "Hoàn thành — Đã đạt mốc SM mục tiêu!");
                return outVal;
            }

            if (!ModConfig.AutoEnabled)
            {
                SetState(outVal, PowerDropState.Idle, "IDLE", "Tat", "Giảm SM (Tạm dừng)");
                return outVal;
            }

            if (Char.isLoadingMap || Char.ischangingMap || me.isTeleport || Controller.isStopReadMessage)
            {
                SetState(outVal, PowerDropState.TravelFuture, "VICTIM_TRAVEL", "Di map", "Đang chuyển map/khu...");
                return outVal;
            }

            int destMap = FutureMapGraph.IsKnownMap(ModConfig.TargetMapId) ? ModConfig.TargetMapId : 92;
            int destZone = ModConfig.TargetZoneId >= 0 ? ModConfig.TargetZoneId : 0;
            bool isDead = me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14;

            // P1: ĐANG Ở ĐÚNG MAP & KHU CHỈ ĐỊNH
            if (TileMap.mapID == destMap && TileMap.zoneID == destZone)
            {
                if (ModConfig.VictimUseYardat)
                {
                    if (_party.AnchorCharId > 0)
                    {
                        _yardat.EnsureFriendedInZone(_party.AnchorCharId, nowMs);
                    }
                    int[] kepIds = _party.GetKepCharIds();
                    for (int i = 0; i < kepIds.Length; i++)
                    {
                        if (kepIds[i] > 0 && kepIds[i] != _party.AnchorCharId)
                        {
                            _yardat.EnsureFriendedInZone(kepIds[i], nowMs);
                        }
                    }
                }

                if (isDead)
                {
                    _aliveNoHitSinceMs = 0;
                    _lastAliveHp = 0;
                    if (_deadInZoneSinceMs == 0) _deadInZoneSinceMs = nowMs;
                    if (ModConfig.IsHomeTeleMode)
                    {
                        _zoneDriver.DriveReturnTown(nowMs);
                        SetState(outVal, PowerDropState.ReturningHome, "VICTIM_DEAD_HOME", "Ve nha", "Đã chết — về nhà giữ 1 HP rồi tele lại...");
                        return outVal;
                    }
                    int fbSec = ModConfig.VictimFallbackHomeSec;
                    if (fbSec > 0 && _party.ReadyKepCount == 0 && (nowMs - _deadInZoneSinceMs) >= fbSec * 1000L)
                    {
                        _zoneDriver.DriveReturnTown(nowMs);
                        SetState(outVal, PowerDropState.ReturningHome, "VICTIM_DEAD_HOME", "Ve nha", "Không còn Acc Kẹp trực quá " + fbSec + "s — tự về nhà goback...");
                        return outVal;
                    }
                    SetState(outVal, PowerDropState.Suicide, "VICTIM_DEAD_WAIT", "Cho HS", "Đã chết — nằm im chờ Acc Kẹp hồi sinh...");
                    return outVal;
                }
                _deadInZoneSinceMs = 0;

                // Ưu tiên số 1 khi đang sống trong khu: TỰ NHẶT LẠI VÀNG RƠI của mình!
                if (ModConfig.VictimAutoPickGold && TryPickDroppedGold(me, nowMs))
                {
                    SetState(outVal, PowerDropState.Suicide, "VICTIM_PICK_GOLD", "Nhat vang", "Đang nhặt lại vàng rơi...");
                    return outVal;
                }

                // Theo dõi xem quái có đang cắn không
                if (_lastAliveHp < 0 || me.cHP < _lastAliveHp)
                {
                    _aliveNoHitSinceMs = nowMs;
                }
                _lastAliveHp = me.cHP;
                if (_aliveNoHitSinceMs == 0) _aliveNoHitSinceMs = nowMs;

                // Giữ vị trí đứng riêng (VictimX, VictimY) nếu đã đặt (có chống kẹt tường)
                int standX = ModConfig.VictimX;
                int standY = ModConfig.VictimY;
                if (standX > 0 && nowMs >= _movePausedUntilMs)
                {
                    int targetY = standY > 24 ? FutureNavigator.FindGroundY(standX, standY) : FutureNavigator.FindGroundY(standX, me.cy);
                    int dx = System.Math.Abs(me.cx - standX);
                    int dy = System.Math.Abs(me.cy - targetY);
                    if (dx > 28 || dy > 42)
                    {
                        if (nowMs - _lastMoveMs >= MoveCooldownMs)
                        {
                            _lastMoveMs = nowMs;
                            _moveFailStreak++;
                            if (_moveFailStreak > 3)
                            {
                                _moveFailStreak = 0;
                                _movePausedUntilMs = nowMs + WallBackoffMs;
                                ModBridge.SendLog("WARN", "Tọa độ Giảm SM (" + standX + "," + targetY + ") bị kẹt tường tại M" + TileMap.mapID + " — hãy bấm 'Lấy TĐ Giảm' lại!");
                            }
                            else
                            {
                                FutureNavigator.TeleTo(standX, targetY);
                            }
                        }
                        SetState(outVal, PowerDropState.SelectingZone, "VICTIM_MOVE", "Ve vi tri", "Đang về tọa độ đứng (" + standX + "," + targetY + ")...");
                        return outVal;
                    }
                    _moveFailStreak = 0;
                }

                // KHÔNG BAO GIỜ ĐÁNH QUÁI — chỉ áp sát quái gần nhất cho quái cắn!
                if (ModConfig.VictimHugMobIfIdle &&
                    (standX <= 0 || (nowMs - _aliveNoHitSinceMs) >= IdleHugAfterMs) &&
                    (nowMs - _lastHugMs) >= HugMobCooldownMs)
                {
                    Mob mob = FindNearestAliveMob(me);
                    if (mob != null)
                    {
                        int dmx = System.Math.Abs(me.cx - mob.x);
                        int dmy = System.Math.Abs(me.cy - mob.y);
                        if (dmx > 28 || dmy > 36)
                        {
                            _lastHugMs = nowMs;
                            int tx = mob.x + (me.cx <= mob.x ? -12 : 12);
                            int ty = FutureNavigator.FindGroundY(tx, mob.y);
                            FutureNavigator.TeleTo(tx, ty);
                            SetState(outVal, PowerDropState.Suicide, "VICTIM_HUG_MOB", "Sat quai", "Áp sát quái cho quái cắn (không đánh)...");
                            return outVal;
                        }
                    }
                }

                string modeTag = ModConfig.IsHomeTeleMode ? "Yardat" : "Namek";
                SetState(outVal, PowerDropState.Suicide, "VICTIM_STAND", "Cho can", "Đứng K" + destZone + " chờ quái cắn [" + modeTag + "]...");
                return outVal;
            }

            // P2: ĐANG Ở SAI MAP HOẶC SAI KHU (về nhà ở chế độ Chùa, hoặc mới login / MKN) -> GOBACK!
            _aliveNoHitSinceMs = 0;
            _lastAliveHp = -1;

            if (isDead)
            {
                _zoneDriver.DriveReturnTown(nowMs);
                SetState(outVal, PowerDropState.ReturningHome, "RETURNING_HOME", "Ve nha", "Chết ngoài map chỉ định — về nhà để goback...");
                return outVal;
            }

            if (ModConfig.VictimUseYardat && _party.HasAnchorInTargetZone(destMap, destZone))
            {
                if (_yardat.TryTeleportToAnyAnchor(me, _party.AnchorCharId, _party.GetKepCharIds(), nowMs))
                {
                    SetState(outVal, PowerDropState.TravelFuture, "VICTIM_YARDAT", "Yardat", "Đang tele Yardat qua Acc Kẹp (M" + destMap + " K" + destZone + ")...");
                    return outVal;
                }
            }

            if (TileMap.mapID != destMap)
            {
                _navigator.StepToward(destMap, ModConfig.UseCapsule, ModConfig.MapDelayMs, nowMs);
                SetState(outVal, PowerDropState.TravelFuture, "VICTIM_TRAVEL", "Di M" + destMap, "Đang goback tới M" + destMap + "...");
                return outVal;
            }

            if ((nowMs - _lastZoneSwitchMs) >= ZoneSwitchRetryMs)
            {
                _lastZoneSwitchMs = nowMs;
                Service.gI().requestChangeZone(destZone, -1);
            }
            SetState(outVal, PowerDropState.SelectingZone, "VICTIM_ZONE", "Vao K" + destZone, "Đang vào khu chỉ định K" + destZone + "...");
            return outVal;
        }

        private bool TryPickDroppedGold(Char me, long nowMs)
        {
            if (GameScr.vItemMap == null || GameScr.vItemMap.size() == 0) return false;
            ItemMap best = null;
            long bestDist = long.MaxValue;
            for (int i = 0; i < GameScr.vItemMap.size(); i++)
            {
                ItemMap it = GameScr.vItemMap.elementAt(i) as ItemMap;
                if (it == null || it.template == null || it.status == 2) continue;
                if (!IsGoldItem(it.template)) continue;
                if (it.playerId != -1 && it.playerId != me.charID) continue;

                long dx = (long)me.cx - it.x;
                long dy = (long)me.cy - it.y;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestDist)
                {
                    bestDist = d2;
                    best = it;
                }
            }
            if (best == null) return false;

            if (nowMs - _lastPickMs < PickGoldCooldownMs) return true;
            _lastPickMs = nowMs;

            int distX = System.Math.Abs(me.cx - best.x);
            int distY = System.Math.Abs(me.cy - best.y);
            if (distX > 65 || distY > 65)
            {
                int gy = FutureNavigator.FindGroundY(best.x, best.y);
                FutureNavigator.TeleTo(best.x, gy);
            }
            me.itemFocus = best;
            Service.gI().pickItem(best.itemMapID);
            return true;
        }

        private static bool IsGoldItem(ItemTemplate tpl)
        {
            if (tpl == null) return false;
            if (tpl.type == Item.TYPE_GOLD) return true;
            int id = tpl.id;
            return id == 76 || id == 188 || id == 189 || id == 190;
        }

        private static Mob FindNearestAliveMob(Char me)
        {
            if (GameScr.vMob == null) return null;
            Mob best = null;
            long bestDist = long.MaxValue;
            for (int i = 0; i < GameScr.vMob.size(); i++)
            {
                Mob m = GameScr.vMob.elementAt(i) as Mob;
                if (m == null || m.isDie || m.hp <= 0 || m.status == 0 || m.status == 1) continue;
                long dx = (long)me.cx - m.x;
                long dy = (long)me.cy - m.y;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestDist)
                {
                    bestDist = d2;
                    best = m;
                }
            }
            return best;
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

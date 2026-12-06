using System;
using System.Text.Json;
using Mod.Core;
using ModKit;

namespace Mod.PowerDrop;

/// <summary>
/// Clean-room Auto Giam SM plugin for .NET 10 NroClient250.
/// Implements both Kep (14-Namek round-robin healer + Boss/PK 40s dodge) and Victim (kep_revive & Yardat 1-HP home_tele).
/// </summary>
public sealed class PowerDropPlugin : ModPluginBase
{
    public static readonly PowerDropPlugin Instance = new PowerDropPlugin();
    public override string Name => "MOD X Auto Giam SM v2.5.0";

    private PowerDropBridge _bridge;
    private readonly PowerDropConfig _cfg = new();
    private readonly PartySyncState _party = new();
    private readonly PowerTracker _tracker = new();
    private readonly YardatHelper _yardat = new();

    private string _accountId = "";
    private string _username = "";
    private string _stateName = "Connecting";
    private string _statusCode = "CONNECTING";
    private string _statusText = "Đang kết nối...";
    private bool _lastHealReady;
    private int _lastHealCdMs;
    private int _manualGoMapId = -1;

    private long _lastTelemetryMs;
    private long _lastZoneSwitchMs;
    private long _lastMoveMs;
    private long _lastBeanMs;
    private long _lastAskClanBeanMs;
    private long _lastCastMs;
    private long _lastReturnTownMs;
    private long _lastAntiAfkMs;
    private long _lastPickMs;
    private long _lastHugMs;
    private long _lastMaintSentMs;

    private bool _wiggleToggle;
    private bool _returningFromRevive;
    private long _victimDeadSeenSinceMs;
    private long _deadInZoneSinceMs;
    private long _aliveNoHitSinceMs;
    private long _lastAliveHp = -1;
    private int _moveFailStreak;
    private long _movePausedUntilMs;
    private long _bossDodgeUntilMs;
    private string _bossDodgeThreat = "";
    private bool _wasDead;
    private int _anchorX;
    private int _anchorY;

    public override void OnInit(Win32Host host)
    {
        _accountId = ModConfig.AccountId;
        if (string.IsNullOrEmpty(_accountId)) _accountId = ModConfig.GetExtra("accountId", "");
        _username = ModConfig.Username;
        _cfg.Role = PowerDropConfig.NormalizeRole(ModConfig.GetExtra("role", "victim"));
        _cfg.AutoEnabled = ModConfig.GetExtraBool("auto", true);
        _cfg.TargetMapId = ModConfig.GetExtraInt("targetMap", 92);
        _cfg.TargetZoneId = ModConfig.GetExtraInt("targetZone", 5);

        int port = ModConfig.IpcPort > 0 ? ModConfig.IpcPort : 20311;
        if (!string.IsNullOrEmpty(_accountId))
        {
            _bridge = new PowerDropBridge(_accountId, _username, _cfg.Role, port);
            _bridge.Start();
        }
    }

    public override void OnShutdown() => _bridge?.Stop();

    public override void OnDisconnected(bool isMainSession)
    {
        if (!isMainSession) return;
        _yardat.OnDisconnected();
        _returningFromRevive = false;
        _victimDeadSeenSinceMs = 0;
        _deadInZoneSinceMs = 0;
        _moveFailStreak = 0;
        _movePausedUntilMs = 0;
        _bossDodgeUntilMs = 0;
    }

    public override void OnMapLoaded(int mapId, int zoneId)
    {
        long now = mSystem.currentTimeMillis();
        _yardat.OnMapLoaded(now);
        _lastZoneSwitchMs = 0;
        _returningFromRevive = false;
        _victimDeadSeenSinceMs = 0;
        _deadInZoneSinceMs = 0;
        _aliveNoHitSinceMs = 0;
        _lastAliveHp = -1;
        _moveFailStreak = 0;
        _movePausedUntilMs = 0;
        _anchorX = 0;
        _anchorY = 0;
        if (_manualGoMapId >= 0 && mapId == _manualGoMapId) _manualGoMapId = -1;
    }

    public override void OnTransportReceived(short maxTime, sbyte transportType)
    {
        bool allowPaid = _cfg.IsKepRole ? _cfg.KepFastFuture : _cfg.FastFutureShip;
        var me = global::Char.myCharz();
        if (allowPaid && me != null && me.checkLuong() >= 1)
            Service.gI().transportNow();
    }

    public override bool OnTeleportShipIntercept(int charId, sbyte shipType)
    {
        var me = global::Char.myCharz();
        if (me == null || charId != me.charID) return false;
        return _cfg.AutoEnabled || _manualGoMapId >= 0;
    }

    public override void OnServerInfo(string text) => HandleNotice(text);
    public override void OnDialog(string text) => HandleNotice(text);

    public override void OnCaptchaImage(byte[] pngBytes, string challenge)
    {
        if (pngBytes == null || pngBytes.Length == 0 || _bridge == null || !_cfg.AutoCaptchaEnabled) return;
        _bridge.SendCaptcha(Guid.NewGuid().ToString("N"), Convert.ToBase64String(pngBytes), challenge ?? "");
    }

    public override void OnTick(int frameTick, long nowMs)
    {
        DrainCommands(nowMs);

        var me = global::Char.myCharz();
        bool inGame = me != null && !string.IsNullOrEmpty(me.cName) && GameCanvas.currentScreen is GameScr;
        if (inGame)
        {
            if (me.cPower > 0) _tracker.OnPowerObserved(me.cPower, nowMs);
            bool deadNow = me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14;
            if (deadNow && !_wasDead) _tracker.OnPlayerDied(me.cPower, nowMs);
            _wasDead = deadNow;

            if (_cfg.AutoEnabled) _yardat.TickFriendPopup(nowMs);

            if (_manualGoMapId >= 0)
            {
                if (TileMap.mapID == _manualGoMapId) { _manualGoMapId = -1; MapRouter.Instance.Cancel(); }
                else { MapRouter.Instance.GoTo(_manualGoMapId); SetState("TravelFuture", "TRAVEL_FUTURE", $"Đang di chuyển tới M{_manualGoMapId}..."); }
            }
            else if (_cfg.IsKepRole)
            {
                TickKep(me, nowMs);
            }
            else
            {
                TickVictim(me, nowMs);
            }
        }
        else
        {
            SetState("Connecting", "CONNECTING", "Đang đăng nhập vào game...");
        }

        if (nowMs - _lastTelemetryMs >= 500L)
        {
            _lastTelemetryMs = nowMs;
            PushTelemetry(me, inGame, nowMs);
        }
    }

    private void TickKep(global::Char me, long nowMs)
    {
        _lastHealReady = false;
        _lastHealCdMs = 0;
        if (!_cfg.AutoEnabled) { SetState("Idle", "IDLE", "Acc Kẹp (Tạm dừng)"); return; }
        if (global::Char.isLoadingMap || global::Char.ischangingMap || me.isTeleport)
        {
            SetState("TravelFuture", "KEP_TRAVEL", "Acc Kẹp: Đang chuyển map/khu...");
            return;
        }
        bool isDead = me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14;
        if (isDead)
        {
            ReturnTown(nowMs);
            SetState("ReturningHome", "KEP_RETURN_HOME", "Acc Kẹp: Chết — về nhà hồi phục...");
            return;
        }
        if (ZoneSafety.IsHomeMap(TileMap.mapID) && (me.cHP < me.cHPFull || me.cMP < me.cMPFull) && TryPickChickenLeg(nowMs))
        {
            SetState("ReturningHome", "KEP_HEAL", "Acc Kẹp: Ăn đùi gà hồi phục tại nhà...");
            return;
        }
        if (_cfg.KepAutoEatBean && me.cHPFull > 0 && me.cMPFull > 0 && nowMs - _lastBeanMs >= 3500L)
        {
            if (me.cHP * 100 <= me.cHPFull * 25 || me.cMP * 100 <= me.cMPFull * 25)
            {
                _lastBeanMs = nowMs;
                GameOps.UseBean();
            }
        }
        if (_cfg.KepAutoAskClanBean && me.clan != null && me.clan.ID > 0 && ZoneSafety.CountBeans(me) <= 2 && nowMs - _lastAskClanBeanMs >= 300000L)
        {
            _lastAskClanBeanMs = nowMs;
            Service.gI().clanMessage(1, "", -1);
        }

        int destMap = _cfg.TargetMapId >= 0 ? _cfg.TargetMapId : 92;
        int destZone = System.Math.Max(0, _cfg.TargetZoneId);

        if (_cfg.BossDodgeEnabled && TileMap.mapID == destMap)
        {
            if (TileMap.zoneID == destZone && ZoneSafety.DetectZoneThreat(me, _party, out string threat))
            {
                _bossDodgeUntilMs = nowMs + 40000L;
                _bossDodgeThreat = threat;
                int safeZ = destZone == 14 ? 13 : destZone + 1;
                if (nowMs - _lastZoneSwitchMs >= 2200L)
                {
                    _lastZoneSwitchMs = nowMs;
                    Service.gI().requestChangeZone(safeZ, -1);
                    _bridge?.SendLog("WARN", $"Acc Kẹp phát hiện {threat} ở K{destZone} → né sang K{safeZ} (40s).");
                }
                SetState("SelectingZone", "BOSS_DODGE", $"Acc Kẹp: Né {threat} sang K{safeZ}...");
                return;
            }
            if (TileMap.zoneID != destZone && nowMs < _bossDodgeUntilMs)
            {
                int rem = (int)((_bossDodgeUntilMs - nowMs + 999L) / 1000L);
                SetState("Paused", "BOSS_DODGE", $"Acc Kẹp: Đang né {_bossDodgeThreat} ({rem}s)...");
                return;
            }
        }

        if (TileMap.mapID != destMap || TileMap.zoneID != destZone)
        {
            if (_cfg.KepUseYardat && _party.HasAnchorInTargetZone(destMap, destZone) &&
                _yardat.TryTeleportToAnchor(me, _party.AnchorCharId, nowMs))
            {
                SetState("TravelFuture", "KEP_YARDAT", $"Acc Kẹp: Tele Yardat sang M{destMap} K{destZone}...");
                return;
            }
            if (TileMap.mapID != destMap)
            {
                MapRouter.Instance.GoTo(destMap);
                SetState("TravelFuture", "KEP_TRAVEL", $"Acc Kẹp: Goback tới M{destMap}...");
                return;
            }
            if (MapRouter.Instance.IsBusy) MapRouter.Instance.Cancel();
            if (nowMs - _lastZoneSwitchMs >= 2200L)
            {
                _lastZoneSwitchMs = nowMs;
                Service.gI().requestChangeZone(destZone, -1);
            }
            SetState("SelectingZone", "KEP_ZONE", $"Acc Kẹp: Đang vào K{destZone}...");
            return;
        }
        if (MapRouter.Instance.IsBusy) MapRouter.Instance.Cancel();

        if (_cfg.KepUseYardat && _party.AnchorCharId > 0 && _party.AnchorCharId != me.charID)
            _yardat.EnsureFriendedInZone(_party.AnchorCharId, nowMs);

        int standX = _cfg.KepX > 0 ? _cfg.KepX : (_anchorX > 0 ? _anchorX : me.cx);
        int standY = _cfg.KepY > 0 ? _cfg.KepY : (_anchorY > 0 ? _anchorY : me.cy);
        if (_anchorX <= 0) { _anchorX = standX; _anchorY = standY; }

        var healSk = FindHealSkill(me);
        bool healReady = EvaluateHealReady(me, healSk, nowMs, out int cdLeft);
        _lastHealReady = healReady;
        _lastHealCdMs = cdLeft;

        if (!_cfg.IsHomeTeleMode)
        {
            var deadVictim = FindDeadVictimInZone(me);
            if (deadVictim != null) { if (_victimDeadSeenSinceMs == 0) _victimDeadSeenSinceMs = nowMs; }
            else { _victimDeadSeenSinceMs = 0; _returningFromRevive = false; }

            bool assigned = _party.IsAssignedReviver(_accountId);
            bool fallback = deadVictim != null && string.IsNullOrEmpty(_party.ReviveAssigneeId) && _victimDeadSeenSinceMs > 0 && (nowMs - _victimDeadSeenSinceMs >= 4000L);
            if (deadVictim != null && healReady && (assigned || fallback))
            {
                CastRevive(me, healSk, deadVictim, nowMs);
                _returningFromRevive = true;
                SetState("Reviving", "KEP_REVIVING", $"Acc Kẹp: Đang hồi sinh {deadVictim.cName}...");
                return;
            }
        }

        if ((_returningFromRevive || _cfg.KepX > 0) && (System.Math.Abs(me.cx - standX) > 32 || System.Math.Abs(me.cy - standY) > 48) && nowMs >= _movePausedUntilMs)
        {
            if (nowMs - _lastMoveMs >= 1500L)
            {
                _lastMoveMs = nowMs;
                if (++_moveFailStreak > 3) { _moveFailStreak = 0; _movePausedUntilMs = nowMs + 25000L; _anchorX = me.cx; _anchorY = me.cy; }
                else ZoneSafety.TeleToGround(standX, standY);
            }
            SetState("SelectingZone", "KEP_MOVE", $"Acc Kẹp: Về vị trí ({standX},{standY})...");
            return;
        }
        _moveFailStreak = 0;
        _returningFromRevive = false;

        RunKepAntiAfk(me, standX, standY, nowMs);
        if (_cfg.IsHomeTeleMode) SetState("Idle", "KEP_STANDBY", $"Acc Kẹp: Giữ khu K{destZone} (Mỏ neo Yardat)");
        else if (!healReady && cdLeft > 0) SetState("Idle", "KEP_COOLDOWN", $"Acc Kẹp: Hồi chiêu Trị thương ({(cdLeft + 999) / 1000}s)...");
        else SetState("Idle", "KEP_STANDBY", $"Acc Kẹp: Sẵn sàng hồi sinh (K{destZone})");
    }

    private void TickVictim(global::Char me, long nowMs)
    {
        if (_tracker.HasReachedTarget(_cfg.TargetPower))
        {
            _cfg.AutoEnabled = false;
            SetState("TargetReached", "TARGET_REACHED", "Hoàn thành — Đã đạt mốc SM mục tiêu!");
            _bridge?.SendLog("INFO", $"Đã đạt mốc SM mục tiêu ({_tracker.CurrentPower}). Dừng auto.");
            return;
        }
        if (!_cfg.AutoEnabled) { SetState("Idle", "IDLE", "Giảm SM (Tạm dừng)"); return; }
        if (global::Char.isLoadingMap || global::Char.ischangingMap || me.isTeleport)
        {
            SetState("TravelFuture", "VICTIM_TRAVEL", "Đang chuyển map/khu...");
            return;
        }

        int destMap = _cfg.TargetMapId >= 0 ? _cfg.TargetMapId : 92;
        int destZone = System.Math.Max(0, _cfg.TargetZoneId);
        bool isDead = me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14;

        if (TileMap.mapID == destMap && TileMap.zoneID == destZone)
        {
            if (MapRouter.Instance.IsBusy) MapRouter.Instance.Cancel();
            if (_cfg.VictimUseYardat)
            {
                if (_party.AnchorCharId > 0) _yardat.EnsureFriendedInZone(_party.AnchorCharId, nowMs);
                foreach (int kid in _party.GetKepCharIds())
                    if (kid > 0 && kid != _party.AnchorCharId) _yardat.EnsureFriendedInZone(kid, nowMs);
            }
            if (isDead)
            {
                _aliveNoHitSinceMs = 0;
                _lastAliveHp = 0;
                if (_deadInZoneSinceMs == 0) _deadInZoneSinceMs = nowMs;
                if (_cfg.IsHomeTeleMode)
                {
                    ReturnTown(nowMs);
                    SetState("ReturningHome", "VICTIM_DEAD_HOME", "Đã chết — về nhà giữ 1 HP rồi tele lại...");
                    return;
                }
                if (_cfg.VictimFallbackHomeSec > 0 && _party.ReadyKepCount == 0 && (nowMs - _deadInZoneSinceMs) >= _cfg.VictimFallbackHomeSec * 1000L)
                {
                    ReturnTown(nowMs);
                    SetState("ReturningHome", "VICTIM_DEAD_HOME", $"Không còn Acc Kẹp quá {_cfg.VictimFallbackHomeSec}s — về nhà goback...");
                    return;
                }
                SetState("DropWait", "VICTIM_DEAD_WAIT", "Đã chết — chờ Acc Kẹp hồi sinh...");
                return;
            }
            _deadInZoneSinceMs = 0;

            if (_cfg.VictimAutoPickGold && TryPickGold(me, nowMs))
            {
                SetState("DropWait", "VICTIM_PICK_GOLD", "Đang nhặt lại vàng rơi...");
                return;
            }
            if (_lastAliveHp < 0 || me.cHP < _lastAliveHp) _aliveNoHitSinceMs = nowMs;
            _lastAliveHp = me.cHP;
            if (_aliveNoHitSinceMs == 0) _aliveNoHitSinceMs = nowMs;

            if (_cfg.VictimX > 0 && nowMs >= _movePausedUntilMs && (System.Math.Abs(me.cx - _cfg.VictimX) > 28 || System.Math.Abs(me.cy - _cfg.VictimY) > 42))
            {
                if (nowMs - _lastMoveMs >= 1500L)
                {
                    _lastMoveMs = nowMs;
                    if (++_moveFailStreak > 3) { _moveFailStreak = 0; _movePausedUntilMs = nowMs + 25000L; }
                    else ZoneSafety.TeleToGround(_cfg.VictimX, _cfg.VictimY > 24 ? _cfg.VictimY : me.cy);
                }
                SetState("SelectingZone", "VICTIM_MOVE", $"Về tọa độ đứng ({_cfg.VictimX},{_cfg.VictimY})...");
                return;
            }
            _moveFailStreak = 0;

            if (_cfg.VictimHugMobIfIdle && (_cfg.VictimX <= 0 || nowMs - _aliveNoHitSinceMs >= 2500L) && nowMs - _lastHugMs >= 2000L)
            {
                var mob = FindNearestAliveMob(me);
                if (mob != null && (System.Math.Abs(me.cx - mob.x) > 28 || System.Math.Abs(me.cy - mob.y) > 36))
                {
                    _lastHugMs = nowMs;
                    ZoneSafety.TeleToGround(mob.x + (me.cx <= mob.x ? -12 : 12), mob.y);
                    SetState("DropWait", "VICTIM_HUG_MOB", "Áp sát quái (không đánh)...");
                    return;
                }
            }
            SetState("DropWait", "VICTIM_STAND", $"Đứng K{destZone} chờ quái [{(_cfg.IsHomeTeleMode ? "Yardat" : "Namek")}]...");
            return;
        }

        // Outside target map/zone (Note: NEVER pick chicken leg at home in home_tele 1-HP mode!)
        if (isDead)
        {
            ReturnTown(nowMs);
            SetState("ReturningHome", "RETURNING_HOME", "Chết ngoài map — về nhà để goback...");
            return;
        }
        if (_cfg.VictimUseYardat && _party.HasAnchorInTargetZone(destMap, destZone) &&
            _yardat.TryTeleportToAnyAnchor(me, _party.AnchorCharId, _party.GetKepCharIds(), nowMs))
        {
            SetState("TravelFuture", "VICTIM_YARDAT", $"Tele Yardat qua Acc Kẹp (M{destMap} K{destZone})...");
            return;
        }
        if (TileMap.mapID != destMap)
        {
            MapRouter.Instance.GoTo(destMap);
            SetState("TravelFuture", "VICTIM_TRAVEL", $"Goback tới M{destMap}...");
            return;
        }
        if (MapRouter.Instance.IsBusy) MapRouter.Instance.Cancel();
        if (nowMs - _lastZoneSwitchMs >= 2200L)
        {
            _lastZoneSwitchMs = nowMs;
            Service.gI().requestChangeZone(destZone, -1);
        }
        SetState("SelectingZone", "VICTIM_ZONE", $"Đang vào K{destZone}...");
    }

    private void CastRevive(global::Char me, Skill sk, global::Char victim, long nowMs)
    {
        int rx = sk.dx > 48 ? sk.dx : 60, ry = sk.dy > 48 ? sk.dy : 60;
        if (System.Math.Abs(victim.cx - me.cx) > rx || System.Math.Abs(victim.cy - me.cy) > ry)
        {
            if (nowMs - _lastMoveMs >= 600L)
            {
                _lastMoveMs = nowMs;
                ZoneSafety.TeleToGround(victim.cx + (me.cx <= victim.cx ? -24 : 24), victim.cy);
            }
            return;
        }
        if (nowMs - _lastCastMs < 800L) return;
        if (me.myskill != sk) { me.myskill = sk; Service.gI().selectSkill(sk.template.id); }
        me.charFocus = victim;
        me.mobFocus = null;
        me.cdir = victim.cx >= me.cx ? 1 : -1;
        var emptyMobs = new MyVector();
        var targets = new MyVector();
        targets.addElement(victim);
        Service.gI().sendPlayerAttack(emptyMobs, targets, -1);
        sk.lastTimeUseThisSkill = nowMs;
        _lastCastMs = nowMs;
    }

    private void RunKepAntiAfk(global::Char me, int standX, int standY, long nowMs)
    {
        string mode = (_cfg.KepAntiAfkMode ?? "wiggle").ToLowerInvariant();
        if (mode == "none") return;
        long interval = mode == "jump" ? 10000L : 12000L;
        if (nowMs - _lastAntiAfkMs < interval) return;
        _lastAntiAfkMs = nowMs;
        _wiggleToggle = !_wiggleToggle;
        if (mode == "jump") ZoneSafety.TeleToGround(standX, _wiggleToggle ? System.Math.Max(24, standY - 36) : standY);
        else ZoneSafety.TeleToGround(System.Math.Max(24, standX + (_wiggleToggle ? 8 : -8)), standY);
    }

    private void ReturnTown(long nowMs)
    {
        if (nowMs - _lastReturnTownMs < 600L) return;
        _lastReturnTownMs = nowMs;
        GameCanvas.endDlg();
        Service.gI().returnTownFromDead();
    }

    private bool TryPickChickenLeg(long nowMs)
    {
        if (GameScr.vItemMap == null || nowMs - _lastPickMs < 600L) return false;
        for (int i = 0; i < GameScr.vItemMap.size(); i++)
        {
            if (GameScr.vItemMap.elementAt(i) is ItemMap im && im.template != null && im.template.id == 74)
            {
                _lastPickMs = nowMs;
                ZoneSafety.TeleToGround(im.x, im.y);
                Service.gI().pickItem(im.itemMapID);
                return true;
            }
        }
        return false;
    }

    private bool TryPickGold(global::Char me, long nowMs)
    {
        if (GameScr.vItemMap == null || nowMs - _lastPickMs < 450L) return false;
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
        _lastPickMs = nowMs;
        if (System.Math.Abs(me.cx - best.x) > 65 || System.Math.Abs(me.cy - best.y) > 65)
            ZoneSafety.TeleToGround(best.x, best.y);
        Service.gI().pickItem(best.itemMapID);
        return true;
    }

    private global::Char FindDeadVictimInZone(global::Char me)
    {
        if (GameScr.vCharInMap == null) return null;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
        {
            if (GameScr.vCharInMap.elementAt(i) is not global::Char c) continue;
            if (c.me || c.charID <= 0 || c.charID == me.charID || c.isCopy) continue;
            if (!_party.IsManagedVictim(c.charID, c.cName)) continue;
            if (c.isDie || c.cHP <= 0 || c.statusMe == 14 || c.statusMe == 5) return c;
        }
        return null;
    }

    private static Mob FindNearestAliveMob(global::Char me)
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

    private static Skill FindHealSkill(global::Char me)
    {
        var vec = me?.vSkill ?? me?.vSkillFight;
        if (vec == null) return null;
        for (int i = 0; i < vec.size(); i++)
            if (vec.elementAt(i) is Skill s && s.template != null && s.template.id == 7) return s;
        return null;
    }

    private static bool EvaluateHealReady(global::Char me, Skill sk, long nowMs, out int cdLeftMs)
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

    private void HandleNotice(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        long now = mSystem.currentTimeMillis();
        _yardat.OnServerText(text, now);
        string low = text.ToLowerInvariant();
        if (low.Contains("bảo trì") || low.Contains("bao tri"))
        {
            bool imm = low.Contains("1 phút") || low.Contains("1 phut") || low.Contains("giây") || low.Contains("sắp bảo trì") || low.Contains("đang bảo trì");
            if (imm && now - _lastMaintSentMs >= 15000L)
            {
                _lastMaintSentMs = now;
                _bridge?.SendServerMaint("imminent|" + text.Trim());
            }
        }
    }

    private void DrainCommands(long nowMs)
    {
        if (_bridge == null) return;
        while (_bridge.TryDequeue(out var cmd))
        {
            try
            {
                using var doc = JsonDocument.Parse(cmd.RawJson);
                var root = doc.RootElement;
                switch (cmd.Cmd)
                {
                    case "set_auto":
                        if (root.TryGetProperty("enabled", out var en)) _cfg.AutoEnabled = en.ValueKind == JsonValueKind.True;
                        break;
                    case "reset_stats":
                        _tracker.Reset(global::Char.myCharz()?.cPower ?? 0, nowMs);
                        break;
                    case "go_map":
                        if (root.TryGetProperty("map_id", out var gm) && gm.TryGetInt32(out int mid) && mid >= 0) _manualGoMapId = mid;
                        break;
                    case "update_config":
                        _cfg.ApplyFromJson(root);
                        ModConfig.LowGraphic = _cfg.BlackScreen || _cfg.ReduceGfx;
                        if (_cfg.TargetFps >= 5) ModConfig.TargetFps = _cfg.TargetFps;
                        break;
                    case "sync_party":
                        _party.ApplyFromJson(root);
                        break;
                    case "captcha_answer":
                        if (root.TryGetProperty("answer", out var ca))
                        {
                            string ans = ca.GetString() ?? "";
                            for (int i = 0; i < ans.Length; i++) Service.gI().mobCapcha(ans[i]);
                        }
                        break;
                    case "quit":
                        Environment.Exit(0);
                        break;
                }
            }
            catch { }
        }
    }

    private void PushTelemetry(global::Char me, bool inGame, long nowMs)
    {
        if (_bridge == null || !_bridge.IsConnected) return;
        bool isDead = me != null && (me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14);
        _bridge.SendTelemetry(new PowerDropTelemetry
        {
            Role = _cfg.Role,
            CharId = me?.charID ?? 0,
            CharName = me?.cName ?? "",
            PosX = me?.cx ?? 0,
            PosY = me?.cy ?? 0,
            InGame = inGame,
            IsDead = isDead,
            HealReady = _cfg.IsKepRole && _lastHealReady,
            HealCdMs = _cfg.IsKepRole ? _lastHealCdMs : 0,
            AutoEnabled = _cfg.AutoEnabled,
            State = _stateName,
            StatusCode = _statusCode,
            Status = _statusText,
            MapId = inGame ? TileMap.mapID : -1,
            MapName = inGame ? (TileMap.mapName ?? "") : "",
            ZoneId = inGame ? TileMap.zoneID : -1,
            OtherPlayers = inGame ? ZoneSafety.CountOtherPlayers(me) : 0,
            CFlag = me?.cFlag ?? 0,
            HP = me?.cHP ?? 0,
            HPMax = me?.cHPFull ?? 0,
            MP = me?.cMP ?? 0,
            MPMax = me?.cMPFull ?? 0,
            Damage = me?.cDamFull ?? 0,
            Defense = (int)(me?.cDefull ?? 0),
            Crit = (int)(me?.cCriticalFull ?? 0),
            Potential = me?.cTiemNang ?? 0,
            HasYardat = YardatHelper.HasAnyYardat(me),
            WearingYardat = YardatHelper.IsWearingYardat(me),
            GameSpeed = _cfg.GameSpeed,
            CurrentPower = _tracker.CurrentPower > 0 ? _tracker.CurrentPower : (me?.cPower ?? 0),
            InitialPower = _tracker.InitialPower,
            ReducedPower = _tracker.ReducedPower,
            LastDrop = _tracker.LastDrop,
            DeathCount = _tracker.DeathCount,
            DropPerMin = _tracker.GetDropPerMin(nowMs),
            TargetPower = _cfg.TargetPower
        });
    }

    private void SetState(string name, string code, string text)
    {
        _stateName = name;
        _statusCode = code;
        _statusText = text;
    }
}

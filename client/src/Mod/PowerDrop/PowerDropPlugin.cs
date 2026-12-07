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
    private readonly InvisibleOutfitHelper _invisible = new();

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
    private long _transportSinceMs;
    private long _lastTransportRetryMs;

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
    private bool _spotReady;
    private int _autoSpotX;
    private int _autoSpotY;
    private long _lastPetStatusMs;
    private long _lastPetInfoMs;
    private bool _petDead;
    private long _petHp;
    private long _petPower;
    private bool _prevPetDead;

    private byte[] _pendingCapPng;
    private string _pendingCapChallenge = "";
    private long _pendingCapSentMs;
    private int _pendingCapRetries;

    public override void OnInit(Win32Host host)
    {
        _accountId = ModConfig.AccountId;
        if (string.IsNullOrEmpty(_accountId)) _accountId = ModConfig.GetExtra("accountId", "");
        _username = ModConfig.Username;
        _cfg.Role = PowerDropConfig.NormalizeRole(ModConfig.GetExtra("role", "victim"));
        _cfg.AutoEnabled = ModConfig.GetExtraBool("auto", true);
        _cfg.TargetMapId = ModConfig.GetExtraInt("targetMap", 92);
        _cfg.TargetZoneId = ModConfig.GetExtraInt("targetZone", 5);
        _cfg.BlackScreen = ModConfig.GetExtraBool("blackScreen", EcoRender.IsBlackout);
        _cfg.ReduceGfx = ModConfig.GetExtraBool("reduceGfx", EcoRender.Mode == EcoMode.Lite);
        _cfg.ShowHud = ModConfig.GetExtraBool("showHud", ModConfig.ShowHud);
        _cfg.PrivacyMode = ModConfig.GetExtraBool("privacy", EcoRender.MaskCredentials);
        _cfg.GameSpeed = (float)ModConfig.ParseDouble(ModConfig.GetExtra("gameSpeed", ""), ModConfig.GameSpeed);
        ApplyRuntimeSettings(allowResize: false);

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
        _invisible.OnDisconnected();
        ClearPendingCaptcha();
        _returningFromRevive = false;
        _victimDeadSeenSinceMs = 0;
        _deadInZoneSinceMs = 0;
        _moveFailStreak = 0;
        _movePausedUntilMs = 0;
        _bossDodgeUntilMs = 0;
        _transportSinceMs = 0;
        _lastTransportRetryMs = 0;
        _spotReady = false;
        _autoSpotX = 0;
        _autoSpotY = 0;
        _petDead = false;
    }

    public override void OnMapLoaded(int mapId, int zoneId)
    {
        long now = mSystem.currentTimeMillis();
        _yardat.OnMapLoaded(now);
        _invisible.OnMapLoaded();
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
        _spotReady = false;
        _autoSpotX = 0;
        _autoSpotY = 0;
        _lastPetInfoMs = 0;
        _petDead = false;
        _transportSinceMs = 0;
        _lastTransportRetryMs = 0;
        if (_manualGoMapId >= 0 && mapId == _manualGoMapId) _manualGoMapId = -1;
    }

    public override bool OnPetInfoReceived(sbyte status) => _cfg.IsPetReviveEnabled;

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
        if (pngBytes == null || pngBytes.Length == 0) return;
        _pendingCapPng = pngBytes;
        _pendingCapChallenge = challenge ?? "";
        _pendingCapSentMs = 0;
        _pendingCapRetries = 0;
        TryForwardPendingCaptcha(Environment.TickCount64);
    }

    public override void OnCaptchaExploded() => ClearPendingCaptcha();

    private void ClearPendingCaptcha()
    {
        _pendingCapPng = null;
        _pendingCapChallenge = "";
        _pendingCapSentMs = 0;
        _pendingCapRetries = 0;
    }

    private void TryForwardPendingCaptcha(long nowMs)
    {
        if (_pendingCapPng == null || _pendingCapPng.Length == 0) return;
        if (GameScr.instance?.mobCapcha == null) { ClearPendingCaptcha(); return; }
        if (_bridge == null || !_bridge.IsConnected || !_cfg.AutoCaptchaEnabled) return;
        if (CaptchaSender.Instance.PendingCount > 0) return;
        if (_pendingCapSentMs > 0 && (_pendingCapRetries >= 6 || nowMs - _pendingCapSentMs < 8000L)) return;
        if (_pendingCapSentMs > 0) _pendingCapRetries++;
        _pendingCapSentMs = nowMs;
        _bridge.SendCaptcha(Guid.NewGuid().ToString("N"), Convert.ToBase64String(_pendingCapPng), _pendingCapChallenge);
    }

    public override void OnTick(int frameTick, long nowMs)
    {
        DrainCommands(nowMs);
        TryForwardPendingCaptcha(nowMs);

        var me = global::Char.myCharz();
        if (GameCanvas.currentScreen is TransportScr ts)
        {
            if (_transportSinceMs == 0) _transportSinceMs = nowMs;
            int maxSec = ts.maxTime > 0 ? ts.maxTime : 15;
            long elapsed = nowMs - _transportSinceMs;
            if (elapsed >= (maxSec + 4) * 1000L && nowMs - _lastTransportRetryMs >= 3000L)
            {
                _lastTransportRetryMs = nowMs;
                Service.gI().transportNow();
            }
            if (elapsed >= System.Math.Max(35000L, (maxSec + 18) * 1000L))
            {
                _transportSinceMs = 0;
                GameScr.gI()?.switchToMe();
                SessionGuard.Instance.ForceRelog("transport-timeout");
                SetState("Connecting", "CONNECTING", "Quá hạn tàu vũ trụ — tự đăng nhập lại...");
            }
            else
            {
                SetState("TravelFuture", "TRAVEL_SHIP", $"Đang bay tàu vũ trụ ({ts.time}/{maxSec}s)...");
            }
        }
        else
        {
            _transportSinceMs = 0;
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
                    else
                    {
                        if (MapRouter.Instance.TargetMapId != _manualGoMapId) MapRouter.Instance.GoTo(_manualGoMapId);
                        SetState("TravelFuture", "TRAVEL_FUTURE", $"Di chuyển tới M{_manualGoMapId} ({MapRouter.Instance.StateLabel})");
                    }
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
                string scr = GameCanvas.currentScreen?.GetType().Name ?? "None";
                string ph = SessionGuard.Instance.Phase.ToString();
                string rsn = SessionGuard.Instance.LastReason;
                string detail = string.IsNullOrEmpty(rsn) ? $"{ph}/{scr}" : $"{ph}/{scr}: {rsn}";
                if (detail.Length > 72) detail = detail.Substring(0, 72);
                SetState("Connecting", "CONNECTING", $"Đang vào game ({detail})");
            }
        }

        bool teleInGame = me != null && !string.IsNullOrEmpty(me.cName) && GameCanvas.currentScreen is GameScr;
        UpdateHudMeta();
        if (nowMs - _lastTelemetryMs >= 500L)
        {
            _lastTelemetryMs = nowMs;
            PushTelemetry(me, teleInGame, nowMs);
        }
    }

    private void TickKep(global::Char me, long nowMs)
    {
        _lastHealReady = false;
        _lastHealCdMs = 0;
        _spotReady = false;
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
        if (ZoneSafety.IsHomeMap(TileMap.mapID) && (me.cHP < me.cHPFull || me.cMP < me.cMPFull) && PetReviveHelper.TryPickChickenLeg(nowMs, ref _lastPickMs))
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
                int picked = GameOps.PickBestZone(excludeCurrent: true);
                int safeZ = picked >= 0 ? picked : (destZone > 0 ? destZone - 1 : 1);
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
                if (MapRouter.Instance.TargetMapId != destMap) MapRouter.Instance.GoTo(destMap);
                SetState("TravelFuture", "KEP_TRAVEL", $"Acc Kẹp: Goback M{destMap} ({MapRouter.Instance.StateLabel})");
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

        bool wantInvisible = _cfg.KepUseInvisible && (me.cgender != 1 || _cfg.IsHomeTeleMode);
        if (wantInvisible && _invisible.TryEnsureWearing(me, nowMs))
        {
            SetState("SelectingZone", "KEP_INVISIBLE", "Acc Kẹp: Đang mặc cải trang Vô Hình...");
            return;
        }
        bool wearingInv = InvisibleOutfitHelper.IsWearingInvisible(me);

        int standX, standY;
        bool hasSpotTarget;
        if (_cfg.AutoMobSpot)
        {
            if (_autoSpotX <= 0 && MobSpotFinder.TryFindZoneSpot(out int mx, out int my))
            {
                _autoSpotX = mx;
                _autoSpotY = my;
            }
            standX = _autoSpotX > 0 ? _autoSpotX : (_anchorX > 0 ? _anchorX : me.cx);
            standY = _autoSpotY > 0 ? _autoSpotY : (_anchorY > 0 ? _anchorY : me.cy);
            hasSpotTarget = _autoSpotX > 0;
        }
        else
        {
            standX = _cfg.KepX > 0 ? _cfg.KepX : (_anchorX > 0 ? _anchorX : me.cx);
            standY = _cfg.KepY > 0 ? _cfg.KepY : (_anchorY > 0 ? _anchorY : me.cy);
            hasSpotTarget = _cfg.KepX > 0;
        }
        if (_anchorX <= 0) { _anchorX = standX; _anchorY = standY; }

        var healSk = PetReviveHelper.FindHealSkill(me);
        bool healReady = PetReviveHelper.EvaluateHealReady(me, healSk, nowMs, out int cdLeft);
        _lastHealReady = healReady;
        _lastHealCdMs = cdLeft;

        if (!_cfg.IsHomeTeleMode)
        {
            var deadTarget = PetReviveHelper.FindDeadReviveTarget(me, _party, _cfg.ReviveTarget, out bool targetIsPet);
            if (deadTarget != null) { if (_victimDeadSeenSinceMs == 0) _victimDeadSeenSinceMs = nowMs; }
            else { _victimDeadSeenSinceMs = 0; _returningFromRevive = false; }

            bool assigned = _party.IsAssignedReviver(_accountId);
            bool fallback = deadTarget != null && string.IsNullOrEmpty(_party.ReviveAssigneeId) && _victimDeadSeenSinceMs > 0 && (nowMs - _victimDeadSeenSinceMs >= 4000L);
            if (deadTarget != null && healReady && (assigned || fallback))
            {
                CastRevive(me, healSk, deadTarget, nowMs);
                _returningFromRevive = true;
                SetState("Reviving", targetIsPet ? "KEP_REVIVING_PET" : "KEP_REVIVING",
                    targetIsPet ? $"Acc Kẹp: Đang hồi sinh Đệ ({deadTarget.cName})..." : $"Acc Kẹp: Đang hồi sinh {deadTarget.cName}...");
                return;
            }
        }

        if ((_returningFromRevive || hasSpotTarget) && (System.Math.Abs(me.cx - standX) > 32 || System.Math.Abs(me.cy - standY) > 48) && nowMs >= _movePausedUntilMs)
        {
            if (nowMs - _lastMoveMs >= 165L)
            {
                _lastMoveMs = nowMs;
                int prevX = me.cx, prevY = me.cy;
                ZoneSafety.StepToGround(standX, standY);
                if (me.cx == prevX && me.cy == prevY)
                {
                    if (++_moveFailStreak > 6) { _moveFailStreak = 0; _movePausedUntilMs = nowMs + 25000L; _anchorX = me.cx; _anchorY = me.cy; }
                }
                else _moveFailStreak = 0;
            }
            SetState("SelectingZone", _cfg.AutoMobSpot ? "KEP_AUTO_SPOT" : "KEP_MOVE",
                _cfg.AutoMobSpot ? $"Acc Kẹp: Vào giữa 2 quái ({standX},{standY})..." : $"Acc Kẹp: Về vị trí ({standX},{standY})...");
            return;
        }
        _moveFailStreak = 0;
        _returningFromRevive = false;
        _spotReady = true;

        if (!wearingInv) RunKepAntiAfk(me, standX, standY, nowMs);
        string tag = wearingInv ? "Vô Hình" : (_cfg.IsHomeTeleMode ? "Mỏ neo Yardat" : $"K{destZone}");
        if (_cfg.IsHomeTeleMode) SetState("Idle", "KEP_STANDBY", $"Acc Kẹp: Giữ khu K{destZone} ({tag}{(_cfg.AutoMobSpot ? " · giữa 2 quái" : "")})");
        else if (!healReady && cdLeft > 0) SetState("Idle", "KEP_COOLDOWN", $"Acc Kẹp: Hồi chiêu Trị thương ({(cdLeft + 999) / 1000}s)...");
        else SetState("Idle", "KEP_STANDBY", $"Acc Kẹp: Sẵn sàng HS [{_cfg.ReviveTarget}] ({tag})");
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

            if (_cfg.IsPetReviveEnabled)
            {
                var myPet = PetReviveHelper.FindMyPetInMap(me);
                _petDead = myPet != null && PetReviveHelper.IsDeadChar(myPet);
                _petHp = myPet?.cHP ?? 0;
                if (me.havePet || myPet != null)
                {
                    if (_lastPetInfoMs == 0 || (_petDead != _prevPetDead && nowMs - _lastPetInfoMs >= 5000L))
                    {
                        _lastPetInfoMs = nowMs;
                        Service.gI().petInfo();
                    }
                    var petObj = global::Char.myPetz();
                    if (petObj != null)
                    {
                        if (petObj.cPower > 0) _petPower = petObj.cPower;
                        if (petObj.petStatus != 0 && nowMs - _lastPetStatusMs >= 5000L)
                        {
                            _lastPetStatusMs = nowMs;
                            Service.gI().petStatus(0); // Đi theo để đệ đứng gần không đánh chết quái
                        }
                    }
                }
                _prevPetDead = _petDead;
            }
            else
            {
                _petDead = false;
            }

            if (_cfg.VictimAutoPickGold && PetReviveHelper.TryPickGold(me, nowMs, ref _lastPickMs))
            {
                SetState("DropWait", "VICTIM_PICK_GOLD", "Đang nhặt lại vàng rơi...");
                return;
            }
            if (_lastAliveHp < 0 || me.cHP < _lastAliveHp) _aliveNoHitSinceMs = nowMs;
            _lastAliveHp = me.cHP;
            if (_aliveNoHitSinceMs == 0) _aliveNoHitSinceMs = nowMs;

            if (_cfg.AutoMobSpot)
            {
                if (nowMs >= _movePausedUntilMs && MobSpotFinder.TryFindZoneSpot(out int mx, out int my) &&
                    (System.Math.Abs(me.cx - mx) > 48 || System.Math.Abs(me.cy - my) > 48))
                {
                    if (nowMs - _lastMoveMs >= 165L)
                    {
                        _lastMoveMs = nowMs;
                        int prevX = me.cx, prevY = me.cy;
                        ZoneSafety.StepToGround(mx, my);
                        if (me.cx == prevX && me.cy == prevY)
                        {
                            if (++_moveFailStreak > 6) { _moveFailStreak = 0; _movePausedUntilMs = nowMs + 25000L; }
                        }
                        else _moveFailStreak = 0;
                    }
                    SetState("DropWait", "VICTIM_HUG_MOB", "Vào giữa 2 quái (không đánh)...");
                    return;
                }
            }
            else if (_cfg.VictimX > 0 && nowMs >= _movePausedUntilMs && (System.Math.Abs(me.cx - _cfg.VictimX) > 28 || System.Math.Abs(me.cy - _cfg.VictimY) > 42))
            {
                if (nowMs - _lastMoveMs >= 165L)
                {
                    _lastMoveMs = nowMs;
                    int prevX = me.cx, prevY = me.cy;
                    ZoneSafety.StepToGround(_cfg.VictimX, _cfg.VictimY > 24 ? _cfg.VictimY : me.cy);
                    if (me.cx == prevX && me.cy == prevY)
                    {
                        if (++_moveFailStreak > 6) { _moveFailStreak = 0; _movePausedUntilMs = nowMs + 25000L; }
                    }
                    else _moveFailStreak = 0;
                }
                SetState("SelectingZone", "VICTIM_MOVE", $"Về tọa độ đứng ({_cfg.VictimX},{_cfg.VictimY})...");
                return;
            }
            _moveFailStreak = 0;

            if (_cfg.VictimHugMobIfIdle && nowMs - _aliveNoHitSinceMs >= 2500L && nowMs - _lastHugMs >= 400L)
            {
                var mob = PetReviveHelper.FindNearestAliveMob(me);
                if (mob != null && (System.Math.Abs(me.cx - mob.x) > 28 || System.Math.Abs(me.cy - mob.y) > 36))
                {
                    _lastHugMs = nowMs;
                    ZoneSafety.StepToGround(mob.x + (me.cx <= mob.x ? -12 : 12), mob.y);
                    SetState("DropWait", "VICTIM_HUG_MOB", "Áp sát quái (không đánh)...");
                    return;
                }
            }
            SetState("DropWait", "VICTIM_STAND", $"Đứng K{destZone} chờ quái [{(_cfg.IsHomeTeleMode ? "Yardat" : $"Namek/{_cfg.ReviveTarget}")}]...");
            return;
        }

        _petDead = false;
        // Outside target map/zone (Note: NEVER pick chicken leg at home in home_tele 1-HP mode!)
        if (isDead)
        {
            ReturnTown(nowMs);
            SetState("ReturningHome", "RETURNING_HOME", "Chết ngoài map — về nhà để goback...");
            return;
        }
        bool yardatWaitAnchor = _yardat.ShouldWaitForAnchor(me, _party, _cfg.VictimUseYardat);
        if (yardatWaitAnchor && TileMap.mapID != destMap)
        {
            if (MapRouter.Instance.IsBusy) MapRouter.Instance.Cancel();
            if (_party.HasAnchorReadyInTargetZone(destMap, destZone))
            {
                if (_yardat.TryTeleportToAnyAnchor(me, _party.AnchorCharId, _party.GetKepCharIds(), nowMs))
                {
                    SetState("TravelFuture", "VICTIM_YARDAT", $"Tele Yardat thẳng sang M{destMap} K{destZone}...");
                    return;
                }
                if (!_yardat.NeedFirstFriendWalk)
                {
                    SetState("TravelFuture", "VICTIM_WAIT_ANCHOR", $"Chờ nhịp tele Yardat sang M{destMap} K{destZone}...");
                    return;
                }
            }
            else
            {
                SetState("TravelFuture", "VICTIM_WAIT_ANCHOR", $"Chờ Acc Kẹp vào vị trí M{destMap} K{destZone}...");
                return;
            }
        }
        if (_cfg.VictimUseYardat && _party.HasAnchorInTargetZone(destMap, destZone) &&
            _yardat.TryTeleportToAnyAnchor(me, _party.AnchorCharId, _party.GetKepCharIds(), nowMs))
        {
            SetState("TravelFuture", "VICTIM_YARDAT", $"Tele Yardat qua Acc Kẹp (M{destMap} K{destZone})...");
            return;
        }
        if (TileMap.mapID != destMap)
        {
            if (MapRouter.Instance.TargetMapId != destMap) MapRouter.Instance.GoTo(destMap);
            SetState("TravelFuture", "VICTIM_TRAVEL", $"Goback M{destMap} ({MapRouter.Instance.StateLabel})");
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
        => PetReviveHelper.CastRevive(me, sk, victim, nowMs, ref _lastMoveMs, ref _lastCastMs);

    private void RunKepAntiAfk(global::Char me, int standX, int standY, long nowMs)
        => PetReviveHelper.RunKepAntiAfk(_cfg.KepAntiAfkMode, standX, standY, nowMs, ref _lastAntiAfkMs, ref _wiggleToggle);

    private void ReturnTown(long nowMs)
    {
        if (nowMs - _lastReturnTownMs < 600L) return;
        _lastReturnTownMs = nowMs;
        GameCanvas.endDlg();
        Service.gI().returnTownFromDead();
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
                        ApplyRuntimeSettings(allowResize: true);
                        _pendingCapSentMs = 0;
                        _pendingCapRetries = 0;
                        break;
                    case "sync_party":
                        _party.ApplyFromJson(root);
                        break;
                    case "captcha_answer":
                        if (root.TryGetProperty("answer", out var ca))
                        {
                            string ans = (ca.GetString() ?? "").Trim();
                            if (ans.Length > 0)
                            {
                                _pendingCapSentMs = nowMs;
                                CaptchaSender.Instance.EnqueueAnswer(ans, requireActiveCaptcha: false);
                            }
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
            WearingInvisible = InvisibleOutfitHelper.IsWearingInvisible(me),
            SpotReady = _cfg.IsKepRole && _spotReady,
            PetDead = !_cfg.IsKepRole && _petDead,
            PetHP = !_cfg.IsKepRole ? _petHp : 0,
            PetPower = !_cfg.IsKepRole ? _petPower : 0,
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

    private void ApplyRuntimeSettings(bool allowResize)
        => PetReviveHelper.ApplyRuntimeSettings(_cfg, allowResize);

    private void UpdateHudMeta()
        => PetReviveHelper.UpdateHudMeta(_cfg, _tracker, _lastHealReady, _lastHealCdMs);

    private void SetState(string name, string code, string text)
    {
        _stateName = name;
        _statusCode = code;
        _statusText = text;
        ModHost.HudStatus = text;
    }
}

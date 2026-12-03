using System;
using System.Globalization;

namespace AutoGiamSM.ClientMod
{
    public sealed class PowerDropController : IPowerDropAutomation
    {
        private readonly PowerTracker _tracker = new PowerTracker();
        private readonly FutureNavigator _navigator = new FutureNavigator();
        private readonly ShipSkipper _shipSkipper = new ShipSkipper();
        private readonly ZoneCombatDriver _driver = new ZoneCombatDriver();
        private readonly PartySyncState _party = new PartySyncState();
        private readonly YardatHelper _yardat = new YardatHelper();
        private readonly KepHealerDriver _kepDriver;
        private readonly VictimStandDriver _victimDriver;

        private static volatile bool _manualTravelActive;
        private int _manualGoMapId;
        private int _lastOtherPlayers;
        private long _blackWaitSinceMs;
        private FsmOutput _lastOutput = new FsmOutput();

        public PowerDropController()
        {
            _kepDriver = new KepHealerDriver(_navigator, _driver, _party, _yardat);
            _victimDriver = new VictimStandDriver(_navigator, _driver, _party, _yardat);
        }

        public static bool IsManualTravelActive
        {
            get { return _manualTravelActive; }
        }

        public void OnGameUpdate()
        {
            long now = mSystem.currentTimeMillis();
            Char me = Char.myCharz();
            bool inGame = GameCanvas.currentScreen == GameScr.instance && me != null;

            // Black-screen Xin cho watchdog: tự gỡ kẹt nếu đã ở GameScr mà cờ loading treo > 6s!
            if (inGame)
            {
                bool stuckBlack = Char.isLoadingMap || LoginScr.isContinueToLogin || ServerListScreen.waitToLogin || ServerListScreen.isWait;
                if (stuckBlack)
                {
                    if (_blackWaitSinceMs == 0) _blackWaitSinceMs = now;
                    else if (now - _blackWaitSinceMs >= 6000L)
                    {
                        _blackWaitSinceMs = 0;
                        Char.isLoadingMap = false;
                        Char.ischangingMap = false;
                        GameCanvas.isLoading = false;
                        LoginScr.isContinueToLogin = false;
                        ServerListScreen.waitToLogin = false;
                        ServerListScreen.isWait = false;
                        Controller.isStopReadMessage = false;
                        GameCanvas.endDlg();
                        try { Service.gI().finishLoadMap(); } catch { }
                        ModBridge.SendLog("WARN", "Phát hiện kẹt màn đen 'Xin chờ' quá 6s — đã tự gỡ kẹt.");
                    }
                }
                else
                {
                    _blackWaitSinceMs = 0;
                }
            }
            else
            {
                _blackWaitSinceMs = 0;
            }

            if (inGame && me.cPower > 0)
            {
                _tracker.OnPowerObserved(me.cPower, now);
            }

            if (inGame)
            {
                AutoCaptcha.Update(now);
            }

            bool captchaActive = inGame && AutoCaptcha.IsActive;
            bool captchaSolving = captchaActive && ModConfig.AutoCaptchaEnabled && !AutoCaptcha.IsExhausted;
            bool hasCaptcha = (captchaActive && !captchaSolving) || (inGame && ModLogin.IsFatalHalted);
            _lastOtherPlayers = inGame ? _driver.CountOtherPlayers(me) : 0;

            if (captchaSolving)
            {
                _lastOutput = new FsmOutput
                {
                    State = PowerDropState.Paused,
                    StateName = "CaptchaSolving",
                    StatusCode = "CAPTCHA_SOLVING",
                    StateShortLabel = "Giai Cap",
                    StatusText = "Đang tự giải CAPTCHA..."
                };
                return;
            }

            if (inGame && !hasCaptcha && ModConfig.AutoEnabled)
            {
                _yardat.TickFriendPopup(now);
            }

            // Manual go-map command overrides temporarily
            if (_manualTravelActive && inGame && !hasCaptcha)
            {
                if (TileMap.mapID == _manualGoMapId)
                {
                    _manualTravelActive = false;
                    ModBridge.SendLog("INFO", "Đã tới map M" + _manualGoMapId + ".");
                }
                else
                {
                    _navigator.StepToward(_manualGoMapId, ModConfig.UseCapsule, ModConfig.MapDelayMs, now);
                    _lastOutput = new FsmOutput
                    {
                        State = PowerDropState.TravelFuture,
                        StateName = "TravelFuture",
                        StatusCode = "TRAVEL_FUTURE",
                        StateShortLabel = "Di M" + _manualGoMapId,
                        StatusText = "Đang di chuyển tới M" + _manualGoMapId + "..."
                    };
                    return;
                }
            }

            if (ModConfig.IsKepRole)
            {
                _lastOutput = _kepDriver.Tick(me, inGame, hasCaptcha, now);
                return;
            }

            bool targetReached = _tracker.HasReachedTarget(ModConfig.TargetPower);
            FsmOutput output = _victimDriver.Tick(me, inGame, hasCaptcha, targetReached, now);
            _lastOutput = output;

            if (output.ShouldStopAuto && ModConfig.AutoEnabled)
            {
                ModConfig.AutoEnabled = false;
                _manualTravelActive = false;
                ModBridge.SendLog("INFO", "Đã đạt mốc SM mục tiêu (" + _tracker.CurrentPower + "). Dừng auto.");
                ModBridge.TickTelemetry();
            }
        }

        public void OnMapLoaded()
        {
            long now = mSystem.currentTimeMillis();
            _navigator.OnMapLoaded(now);
            _driver.OnMapLoaded(now);
            _yardat.OnMapLoaded(now);
            _kepDriver.OnMapLoaded(now);
            _victimDriver.OnMapLoaded();

            if (_manualTravelActive && TileMap.mapID == _manualGoMapId)
            {
                _manualTravelActive = false;
                ModBridge.SendLog("INFO", "Đã tới map M" + _manualGoMapId + ".");
            }
            ModBridge.TickTelemetry();
        }

        public void OnMapTransReceived()
        {
            _navigator.OnMapTransReceived(mSystem.currentTimeMillis());
        }

        public void OnZoneDataReceived()
        {
            _driver.OnZoneDataReceived(mSystem.currentTimeMillis());
        }

        public bool OnFriendListReceived()
        {
            return _yardat.OnFriendListReceived();
        }

        public void OnPlayerDied(long newPower)
        {
            long now = mSystem.currentTimeMillis();
            _tracker.OnPlayerDied(newPower, now);
            ModBridge.TickTelemetry();
        }

        public void OnPowerChanged(long newPower)
        {
            _tracker.OnPowerObserved(newPower, mSystem.currentTimeMillis());
        }

        public void OnAttackedByPlayer(int attackerCharId)
        {
            // Kept for hook compatibility
        }

        public void OnPartySync(
            int targetMapId,
            int targetZoneId,
            int anchorCharId,
            string anchorUsername,
            string anchorCharName,
            int anchorMapId,
            int anchorZoneId,
            int[] kepCharIds,
            int readyKepCount,
            int victimCharId,
            string victimUsername,
            string victimCharName,
            bool victimDead,
            int victimX,
            int victimY,
            string reviveAssigneeId,
            int[] victimCharIds,
            string[] victimNames,
            int[] allyCharIds,
            string[] allyNames)
        {
            _party.ApplySync(
                targetMapId, targetZoneId,
                anchorCharId, anchorUsername, anchorCharName, anchorMapId, anchorZoneId,
                kepCharIds, readyKepCount,
                victimCharId, victimUsername, victimCharName, victimDead, victimX, victimY,
                reviveAssigneeId,
                victimCharIds, victimNames, allyCharIds, allyNames,
                mSystem.currentTimeMillis());
        }

        public void OnSystemMessage(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            long now = mSystem.currentTimeMillis();
            _yardat.OnSystemMessage(text, now);
            PowerDropSafety.CheckMaintenanceNotice(text, now);
        }

        public bool OnTransportShow() { return _shipSkipper.OnTransportShow(); }
        public bool OnTeleportDepart(sbyte kind) { return _shipSkipper.OnTeleportDepart(kind); }
        public bool OnTeleportArrive(sbyte teleportType) { return _shipSkipper.OnTeleportArrive(teleportType); }
        public bool TrySkipTeleportPod(Teleport tp) { return _shipSkipper.TrySkipTeleportPod(tp); }

        public bool OnChatCommand(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string trimmed = text.Trim();
            string lower = trimmed.ToLowerInvariant();

            if (lower == "gsm")
            {
                SetAutoEnabled(!ModConfig.AutoEnabled, "chat");
                NotifyChat("Auto Giam SM: " + (ModConfig.AutoEnabled ? "BAT" : "TAT"));
                return true;
            }
            if (lower == "gsm on" || lower == "gsm 1")
            {
                SetAutoEnabled(true, "chat");
                NotifyChat("Auto Giam SM: BAT");
                return true;
            }
            if (lower == "gsm off" || lower == "gsm 0" || lower == "gsmstop")
            {
                _manualTravelActive = false;
                SetAutoEnabled(false, "chat");
                NotifyChat("Auto Giam SM: TAT");
                return true;
            }
            if (lower == "hud" || lower == "/hud")
            {
                ModConfig.ShowHud = !ModConfig.ShowHud;
                NotifyChat("Thong so nhan vat (HUD): " + (ModConfig.ShowHud ? "BAT" : "TAT"));
                return true;
            }
            if (lower == "yardat" || lower == "/yardat")
            {
                Char me = Char.myCharz();
                bool ok = _yardat.EnsureEquipped(me, mSystem.currentTimeMillis());
                NotifyChat(ok ? "Dang mac Cai trang Yardat" : (YardatHelper.HasAnyYardat(me) ? "Dang mac Yardat..." : "Khong tim thay Yardat trong tui"));
                return true;
            }
            if (lower.StartsWith("tdg ", StringComparison.Ordinal))
            {
                float spd;
                if (float.TryParse(trimmed.Substring(4).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out spd))
                {
                    ModConfig.GameSpeed = ModConfig.ClampSpeed(spd);
                    ModConfig.ApplyGameSpeed();
                    NotifyChat("Toc do game: x" + ModConfig.GameSpeed.ToString("0.0"));
                }
                return true;
            }
            if (lower.StartsWith("gsmmap ", StringComparison.Ordinal))
            {
                int mapId;
                if (int.TryParse(trimmed.Substring(7).Trim(), out mapId) && mapId > 0)
                {
                    GoToMap(mapId);
                    NotifyChat("Dang di chuyen toi map " + mapId);
                }
                return true;
            }
            return false;
        }

        public void OnDisconnected()
        {
            _tracker.OnDisconnected();
            _navigator.OnDisconnected();
            _driver.ResetTransient();
            _yardat.OnDisconnected();
            _kepDriver.OnDisconnected();
            _victimDriver.OnDisconnected();
        }

        public void OnConfigUpdated()
        {
            _driver.ClearZoneBlacklist();
            _kepDriver.OnConfigUpdated();
            _victimDriver.OnConfigUpdated();
            if (!ModConfig.IsKepRole && _tracker.HasReachedTarget(ModConfig.TargetPower))
            {
                ModConfig.AutoEnabled = false;
            }
            ModBridge.TickTelemetry();
        }

        public void SetAutoEnabled(bool enabled, string source)
        {
            if (enabled && !ModConfig.IsKepRole && _tracker.HasReachedTarget(ModConfig.TargetPower))
            {
                ModConfig.AutoEnabled = false;
                ModBridge.SendLog("INFO", "Đã đạt mốc SM mục tiêu (" + _tracker.CurrentPower + "). Không thể bật auto.");
                ModBridge.TickTelemetry();
                return;
            }
            ModConfig.AutoEnabled = enabled;
            if (!enabled)
            {
                _manualTravelActive = false;
            }
            else
            {
                _navigator.ResetTrip();
            }
            ModBridge.SendLog("INFO", (enabled ? "Bật" : "Tắt") + " auto từ " + (source ?? "system") + ".");
            ModBridge.TickTelemetry();
        }

        public void ResetStats()
        {
            Char me = Char.myCharz();
            long curPower = me != null && me.cPower > 0 ? me.cPower : _tracker.CurrentPower;
            _tracker.Reset(curPower, mSystem.currentTimeMillis());
            ModBridge.SendLog("INFO", "Đã reset thống kê SM.");
            ModBridge.TickTelemetry();
        }

        public void GoToMap(int mapId)
        {
            if (!FutureMapGraph.IsKnownMap(mapId))
            {
                ModBridge.SendLog("WARN", "Bỏ qua lệnh đi map không hợp lệ: M" + mapId + ".");
                return;
            }
            Char me = Char.myCharz();
            int gender = me != null ? me.cgender : 0;
            if (TileMap.mapID >= 0 && TileMap.mapID != mapId &&
                !FutureMapGraph.FindShortestPath(TileMap.mapID, mapId, gender, null).Found)
            {
                ModBridge.SendLog("WARN", "Bỏ qua lệnh đi map không thể tới: M" + mapId + ".");
                return;
            }
            _manualGoMapId = mapId;
            _manualTravelActive = true;
            _navigator.ResetTrip();
            ModBridge.SendLog("INFO", "Bắt đầu đi tới map M" + mapId + ".");
            ModBridge.TickTelemetry();
        }

        public AutomationSnapshot GetSnapshot()
        {
            long now = mSystem.currentTimeMillis();
            Char me = Char.myCharz();
            long livePower = me != null && me.cPower > 0 ? me.cPower : 0;
            if (livePower > 0 && _tracker.InitialPower <= 0)
            {
                _tracker.OnPowerObserved(livePower, now);
            }

            FsmOutput cur = _lastOutput ?? new FsmOutput();
            return new AutomationSnapshot
            {
                StateName = cur.StateName,
                StateShortLabel = cur.StateShortLabel,
                StatusCode = cur.StatusCode,
                StatusText = cur.StatusText,
                InitialPower = _tracker.InitialPower,
                CurrentPower = _tracker.CurrentPower > 0 ? _tracker.CurrentPower : livePower,
                ReducedPower = _tracker.ReducedPower,
                LastDrop = _tracker.LastDrop,
                DeathCount = _tracker.DeathCount,
                DropPerMin = _tracker.GetDropPerMin(now),
                OtherPlayers = _lastOtherPlayers,
                HealReady = ModConfig.IsKepRole && _kepDriver.LastHealReady,
                HealCdMs = ModConfig.IsKepRole ? _kepDriver.LastHealCdMs : 0
            };
        }

        private static void NotifyChat(string msg)
        {
            if (GameScr.info1 != null)
            {
                GameScr.info1.addInfo(msg, 0);
            }
        }
    }
}

using System;
using System.Globalization;
using UnityEngine;

namespace AutoGiamSM.ClientMod
{
    public static class ModConfig
    {
        private static readonly object CredentialLock = new object();
        private static volatile bool _parsed;
        private static string _password = string.Empty;

        public static bool IsManaged { get; private set; }
        public static string AccountId { get; private set; } = string.Empty;
        public static string Username { get; private set; } = string.Empty;
        public static string Host { get; private set; } = string.Empty;
        public static int Port { get; private set; }
        public static string ServerName { get; private set; } = string.Empty;
        public static int ServerIndex { get; private set; } = -1;
        public static int IpcPort { get; private set; }
        public static string ProxyRaw { get; private set; } = string.Empty;

        public static bool AutoEnabled { get; set; }
        public static string Role { get; set; } = PartySyncState.RoleVictim;
        public static bool IsKepRole
        {
            get { return string.Equals(Role, PartySyncState.RoleKep, StringComparison.OrdinalIgnoreCase); }
        }

        // Map & Khu cố định
        public static int TargetMapId { get; set; } = 92;
        public static int TargetZoneId { get; set; } = 5;

        // Cài đặt riêng Acc Kẹp (Namek hồi sinh tuần tự)
        public static int KepX { get; set; }
        public static int KepY { get; set; }
        public static string KepAntiAfkMode { get; set; } = "wiggle";
        public static bool KepAutoEatBean { get; set; } = true;
        public static bool KepAutoAskClanBean { get; set; } = true;
        public static bool KepUseYardat { get; set; }
        public static bool KepFastFuture { get; set; }

        // Cài đặt riêng Acc Giảm SM
        public static string VictimMode { get; set; } = "kep_revive";
        public static bool IsHomeTeleMode
        {
            get { return string.Equals(VictimMode, "home_tele", StringComparison.OrdinalIgnoreCase); }
        }
        public static long TargetPower { get; set; }
        public static int VictimX { get; set; }
        public static int VictimY { get; set; }
        public static bool VictimHugMobIfIdle { get; set; } = true;
        public static bool VictimUseYardat { get; set; } = true;
        public static bool VictimAutoPickGold { get; set; } = true;
        public static int VictimFallbackHomeSec { get; set; } = 45;
        public static bool UseCapsule { get; set; } = true;
        public static bool FastFutureShip { get; set; }

        // An toàn 24/7, Auto Captcha & VPS
        public static bool AutoCaptchaEnabled { get; set; } = true;
        public static bool BossDodgeEnabled { get; set; } = true;
        public static bool BlackScreen { get; set; }
        public static bool ReduceGfx { get; set; }

        // Cài đặt Hệ thống & Giao diện
        public static float GameSpeed { get; set; } = 2.0f;
        public static bool ShowHud { get; set; } = true;
        public static bool PrivacyMode { get; set; }
        public static int MapDelayMs { get; set; } = 220;
        public static int WindowWidth { get; set; } = 480;
        public static int WindowHeight { get; set; } = 320;
        public static int TargetFps { get; set; } = 35;

        private static int _lastCanvasScreenW;
        private static int _lastCanvasScreenH;

        // Legacy compatibility props (kept for older helper classes)
        public static int MaxOtherPlayers { get; set; }
        public static bool EatChickenAtHome { get; set; }

        public static bool HasCredentials
        {
            get
            {
                lock (CredentialLock)
                {
                    return !string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(_password);
                }
            }
        }

        public static void SetPassword(string password)
        {
            lock (CredentialLock)
            {
                _password = password ?? string.Empty;
            }
        }

        public static string GetPassword()
        {
            lock (CredentialLock)
            {
                return _password;
            }
        }

        public static void ApplyGameSpeed()
        {
            if (!IsManaged) return;
            try
            {
                float spd = ClampSpeed(GameSpeed);
                if (System.Math.Abs(Time.timeScale - spd) > 0.01f)
                {
                    Time.timeScale = spd;
                }
            }
            catch { }
        }

        public static void SyncCanvasResolutionIfChanged()
        {
            if (!IsManaged) return;
            try
            {
                int sw = Screen.width;
                int sh = Screen.height;
                if (sw < 240 || sh < 160) return;
                if (_lastCanvasScreenW == sw && _lastCanvasScreenH == sh) return;
                bool hadBefore = _lastCanvasScreenW > 0 && _lastCanvasScreenH > 0;
                _lastCanvasScreenW = sw;
                _lastCanvasScreenH = sh;
                if (!hadBefore) return;

                // Giữ nguyên mGraphics.zoomLevel lúc khởi chạy để tránh vỡ sprite/font khi đổi size live
                ScaleGUI.initScaleGUI();
                if (MotherCanvas.instance != null)
                {
                    GameCanvas.w = MotherCanvas.instance.getWidthz();
                    GameCanvas.h = MotherCanvas.instance.getHeightz();
                    GameCanvas.hw = GameCanvas.w / 2;
                    GameCanvas.hh = GameCanvas.h / 2;
                    GameScr.d = ((GameCanvas.w <= GameCanvas.h) ? GameCanvas.h : GameCanvas.w) + 20;
                    GameScr.gW = GameCanvas.w;
                    GameScr.gH = GameCanvas.h;
                    if (GameCanvas.currentScreen == GameScr.instance && Char.myCharz() != null)
                    {
                        GameScr.loadCamera(false, Char.myCharz().cx, Char.myCharz().cy);
                        GameScr.gI().resetButton();
                    }
                }
            }
            catch { }
        }

        public static void ParseCommandLine()
        {
            if (_parsed) return;
            _parsed = true;

            string[] args;
            try { args = Environment.GetCommandLineArgs(); }
            catch { args = new string[0]; }

            for (int i = 1; i < args.Length - 1; i++)
            {
                string flag = args[i];
                string val = args[i + 1];
                if (IsKnownFlag(flag) && IsKnownFlag(val)) continue;

                if (flag == "--id") { AccountId = val ?? string.Empty; IsManaged = true; i++; }
                else if (flag == "--user") { Username = val ?? string.Empty; IsManaged = true; i++; }
                else if (flag == "--pass") { SetPassword(val); i++; }
                else if (flag == "--host") { Host = val != null ? val.Trim() : string.Empty; IsManaged = true; i++; }
                else if (flag == "--port") { int p; if (int.TryParse(val, out p) && p > 0 && p <= 65535) Port = p; IsManaged = true; i++; }
                else if (flag == "--sv-name") { ServerName = val != null ? val.Trim() : string.Empty; IsManaged = true; i++; }
                else if (flag == "--sv-index") { int sv; if (int.TryParse(val, out sv)) ServerIndex = sv; IsManaged = true; i++; }
                else if (flag == "--ipc") { int ipc; if (int.TryParse(val, out ipc) && ipc > 0 && ipc <= 65535) IpcPort = ipc; IsManaged = true; i++; }
                else if (flag == "--proxy") { ProxyRaw = val ?? string.Empty; i++; }
                else if (flag == "--auto") { AutoEnabled = ParseBool(val, false); i++; }
                else if (flag == "--role") { Role = PartySyncState.NormalizeRole(val); i++; }
                else if (flag == "--target-map") { int m; if (int.TryParse(val, out m) && FutureMapGraph.IsKnownMap(m)) TargetMapId = m; i++; }
                else if (flag == "--target-zone") { int z; if (int.TryParse(val, out z) && z >= 0 && z <= 200) TargetZoneId = z; i++; }
                else if (flag == "--kep-x") { int x; if (int.TryParse(val, out x) && x >= 0) KepX = x; i++; }
                else if (flag == "--kep-y") { int y; if (int.TryParse(val, out y) && y >= 0) KepY = y; i++; }
                else if (flag == "--kep-anti-afk") { KepAntiAfkMode = NormalizeAntiAfk(val); i++; }
                else if (flag == "--kep-auto-bean") { KepAutoEatBean = ParseBool(val, true); i++; }
                else if (flag == "--kep-ask-bean") { KepAutoAskClanBean = ParseBool(val, true); i++; }
                else if (flag == "--kep-use-yardat") { KepUseYardat = ParseBool(val, false); i++; }
                else if (flag == "--kep-fast-future") { KepFastFuture = ParseBool(val, false); i++; }
                else if (flag == "--victim-mode") { VictimMode = NormalizeVictimMode(val); i++; }
                else if (flag == "--victim-x") { int x; if (int.TryParse(val, out x) && x >= 0) VictimX = x; i++; }
                else if (flag == "--victim-y") { int y; if (int.TryParse(val, out y) && y >= 0) VictimY = y; i++; }
                else if (flag == "--victim-hug-mob") { VictimHugMobIfIdle = ParseBool(val, true); i++; }
                else if (flag == "--victim-use-yardat") { VictimUseYardat = ParseBool(val, true); i++; }
                else if (flag == "--victim-pick-gold") { VictimAutoPickGold = ParseBool(val, true); i++; }
                else if (flag == "--victim-fallback-sec") { int fb; if (int.TryParse(val, out fb) && fb >= 0 && fb <= 600) VictimFallbackHomeSec = fb; i++; }
                else if (flag == "--target-power") { long tp; if (long.TryParse(val, out tp) && tp >= 0) TargetPower = tp; i++; }
                else if (flag == "--fast-future") { FastFutureShip = ParseBool(val, false); i++; }
                else if (flag == "--use-capsule") { UseCapsule = ParseBool(val, true); i++; }
                else if (flag == "--auto-captcha") { AutoCaptchaEnabled = ParseBool(val, true); i++; }
                else if (flag == "--boss-dodge") { BossDodgeEnabled = ParseBool(val, true); i++; }
                else if (flag == "--black-screen") { BlackScreen = ParseBool(val, false); i++; }
                else if (flag == "--reduce-gfx") { ReduceGfx = ParseBool(val, false); i++; }
                else if (flag == "--map-delay") { int md; if (int.TryParse(val, out md) && md >= 50) MapDelayMs = md; i++; }
                else if (flag == "--w") { int w; if (int.TryParse(val, out w) && w >= 240) WindowWidth = w; i++; }
                else if (flag == "--h") { int h; if (int.TryParse(val, out h) && h >= 160) WindowHeight = h; i++; }
                else if (flag == "--fps") { int f; if (int.TryParse(val, out f)) TargetFps = ClampFps(f); i++; }
                else if (flag == "--game-speed") { float sp; if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out sp)) GameSpeed = ClampSpeed(sp); i++; }
                else if (flag == "--show-hud") { ShowHud = ParseBool(val, true); i++; }
                else if (flag == "--privacy") { PrivacyMode = ParseBool(val, false); i++; }
            }

            if (string.IsNullOrEmpty(AccountId) && !string.IsNullOrEmpty(Username))
            {
                AccountId = Username;
            }
        }

        public static void ApplyRuntimeSettings(
            int targetMap,
            int targetZone,
            int kepX,
            int kepY,
            string kepAntiAfk,
            bool kepAutoBean,
            bool kepAskBean,
            bool kepUseYardat,
            bool kepFastFuture,
            string victimMode,
            int victimX,
            int victimY,
            bool victimHugMob,
            bool victimUseYardat,
            bool victimAutoPickGold,
            int victimFallbackSec,
            long targetPower,
            bool fastFuture,
            bool useCapsule,
            bool autoCaptcha,
            bool bossDodge,
            bool blackScreen,
            bool reduceGfx,
            int mapDelay,
            int fps,
            float gameSpeed,
            bool showHud,
            bool privacyMode,
            int winW,
            int winH,
            string role)
        {
            if (FutureMapGraph.IsKnownMap(targetMap)) TargetMapId = targetMap;
            if (targetZone >= 0 && targetZone <= 200) TargetZoneId = targetZone;
            if (kepX >= 0) KepX = kepX;
            if (kepY >= 0) KepY = kepY;
            KepAntiAfkMode = NormalizeAntiAfk(kepAntiAfk);
            KepAutoEatBean = kepAutoBean;
            KepAutoAskClanBean = kepAskBean;
            KepUseYardat = kepUseYardat;
            KepFastFuture = kepFastFuture;
            VictimMode = NormalizeVictimMode(victimMode);
            if (victimX >= 0) VictimX = victimX;
            if (victimY >= 0) VictimY = victimY;
            VictimHugMobIfIdle = victimHugMob;
            VictimUseYardat = victimUseYardat;
            VictimAutoPickGold = victimAutoPickGold;
            if (victimFallbackSec >= 0 && victimFallbackSec <= 600) VictimFallbackHomeSec = victimFallbackSec;
            if (targetPower >= 0) TargetPower = targetPower;
            FastFutureShip = fastFuture;
            UseCapsule = useCapsule;
            AutoCaptchaEnabled = autoCaptcha;
            BossDodgeEnabled = bossDodge;
            BlackScreen = blackScreen;
            ReduceGfx = reduceGfx;
            if (mapDelay >= 50) MapDelayMs = mapDelay;
            GameSpeed = ClampSpeed(gameSpeed);
            ShowHud = showHud;
            if (PrivacyMode != privacyMode)
            {
                PrivacyMode = privacyMode;
                WindowTitleHelper.Invalidate();
            }
            if (!string.IsNullOrEmpty(role))
            {
                Role = PartySyncState.NormalizeRole(role);
                WindowTitleHelper.Invalidate();
            }
            if (winW >= 320 && winH >= 240 &&
                (winW != WindowWidth || winH != WindowHeight || Screen.width != winW || Screen.height != winH))
            {
                WindowWidth = winW;
                WindowHeight = winH;
                try { Screen.SetResolution(WindowWidth, WindowHeight, false); } catch { }
            }
            if (fps > 0)
            {
                TargetFps = ClampFps(fps);
                try { Application.targetFrameRate = TargetFps; } catch { }
            }
            ApplyGameSpeed();
        }

        public static float ClampSpeed(float speed)
        {
            if (float.IsNaN(speed) || float.IsInfinity(speed) || speed <= 0f) return 2.0f;
            if (speed < 1.0f) return 1.0f;
            if (speed > 3.0f) return 3.0f;
            return speed;
        }

        private static string NormalizeVictimMode(string val)
        {
            if (!string.IsNullOrEmpty(val) &&
                string.Equals(val.Trim(), "home_tele", StringComparison.OrdinalIgnoreCase))
            {
                return "home_tele";
            }
            return "kep_revive";
        }

        private static string NormalizeAntiAfk(string val)
        {
            if (string.IsNullOrEmpty(val)) return "wiggle";
            string s = val.Trim().ToLowerInvariant();
            if (s == "wiggle" || s == "jump" || s == "none") return s;
            return "wiggle";
        }

        private static bool ParseBool(string val, bool fallback)
        {
            if (string.IsNullOrEmpty(val)) return fallback;
            string s = val.Trim();
            if (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int ClampFps(int fps)
        {
            if (fps < 5) return 5;
            if (fps > 120) return 120;
            return fps;
        }

        private static bool IsKnownFlag(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return false;
            return arg.StartsWith("--", StringComparison.Ordinal);
        }
    }
}

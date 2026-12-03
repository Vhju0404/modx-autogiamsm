using System;

namespace AutoGiamSM.ClientMod
{
    public static class ModLogin
    {
        private static readonly long[] BackoffStepsMs = new long[] { 4000L, 8000L, 15000L, 30000L };

        private static volatile string _statusCode = "INIT";
        private static volatile string _statusText = "Đang khởi động...";
        private static volatile bool _hasLoggedInOnce;

        private static long _splashEnterMs;
        private static long _downloadStartMs;
        private static long _waitHandshakeStartMs;
        private static long _connectStartedMs;
        private static long _inGameDropStartMs;
        private static long _nextAllowedAttemptMs;
        private static long _loginSentAtMs;
        private static bool _loginInFlight;
        private static bool _fatalHalted;
        private static int _backoffIndex;
        private static string _waitReasonCode = "DISCONNECTED_WAIT";
        private static string _waitPrefix = "Mất kết nối — chờ vào lại";

        public static string StatusCode { get { return _statusCode; } }
        public static string StatusText { get { return _statusText; } }
        public static bool HasLoggedInOnce { get { return _hasLoggedInOnce; } }
        public static bool IsFatalHalted { get { return _fatalHalted; } }

        public static void Initialize() { SetStatus("INIT", "Đang khởi động..."); }

        public static void MarkInGame()
        {
            _hasLoggedInOnce = true; _backoffIndex = 0; _loginInFlight = false;
            _splashEnterMs = 0; _downloadStartMs = 0; _waitHandshakeStartMs = 0;
            _connectStartedMs = 0; _inGameDropStartMs = 0; _nextAllowedAttemptMs = 0;
        }

        public static void OnSplashUpdate()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            if (_splashEnterMs == 0) { _splashEnterMs = mSystem.currentTimeMillis(); SetStatus("CONNECTING", "Đang kết nối máy chủ..."); }
        }

        public static void OnMainSessionConnected()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            _splashEnterMs = 0;
            if (!ServerListScreen.loadScreen) SetStatus("WAIT_HANDSHAKE", "Đang bắt tay máy chủ...");
        }

        public static void OnServerListLoaded()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            if (ServerListScreen.loadScreen)
            {
                _downloadStartMs = 0;
                if (ModConfig.HasCredentials) SetStatus("WAIT_HANDSHAKE", "Đang chuẩn bị đăng nhập...");
                else SetStatus("WAIT_CREDENTIALS", "Chờ thông tin đăng nhập từ QLTK...");
            }
            else TryTriggerResourceDownload();
        }

        public static void OnServerListUpdate()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            if (!ServerListScreen.loadScreen) TryTriggerResourceDownload();
        }

        public static void OnDownloadDataShow()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            SetStatus("DOWNLOADING", "Đang tải dữ liệu game...");
            TryTriggerResourceDownload();
        }

        public static void RequestAutoLogin()
        {
            if (!ModConfig.IsManaged || _fatalHalted) return;
            long now = mSystem.currentTimeMillis();
            if (_nextAllowedAttemptMs > now) return;
            if (!ModConfig.HasCredentials) { SetStatus("WAIT_CREDENTIALS", "Chờ thông tin đăng nhập từ QLTK..."); return; }
            if (!ServerListScreen.loadScreen) { SetStatus("WAIT_HANDSHAKE", "Đang kiểm tra dữ liệu game..."); return; }
            if (IsLoginReady() && !_loginInFlight) SendManagedLogin(now);
        }

        public static void ScheduleRelogin(long delayMs)
        {
            long now = mSystem.currentTimeMillis();
            if (delayMs < 500L) delayMs = 500L;
            _loginInFlight = false; _waitHandshakeStartMs = 0; _nextAllowedAttemptMs = now + delayMs;
            _waitReasonCode = "DISCONNECTED_WAIT"; _waitPrefix = "Mất kết nối — chờ vào lại";
        }

        public static bool IsLoginReady()
        {
            if (!Session_ME.gI().IsReadyForLogin()) return false;
            if (!GameMidlet.isConnect2 || Session_ME2.gI().IsReadyForSub()) return true;
            long keyAt = Session_ME.keyCompletedAt;
            return !(keyAt > 0 && mSystem.currentTimeMillis() - keyAt < 2500L);
        }

        public static void OnConnectionFail(bool fromSplash)
        {
            if (!ModConfig.IsManaged) return;
            _splashEnterMs = 0; _downloadStartMs = 0; _waitHandshakeStartMs = 0; _connectStartedMs = 0; _loginInFlight = false;
            ApplyBackoffFailure(fromSplash);
        }

        public static void OnDisconnected()
        {
            if (!ModConfig.IsManaged) return;
            _splashEnterMs = 0; _downloadStartMs = 0; _waitHandshakeStartMs = 0; _connectStartedMs = 0; _loginInFlight = false;
            ApplyBackoffFailure(false);
        }

        public static void OnServerMessage(string text) { HandleServerNotice(text); }
        public static void OnDialogMessage(string text) { HandleServerNotice(text); }

        public static void TickGlobal()
        {
            if (!ModConfig.IsManaged) return;
            if (_fatalHalted)
            {
                _waitHandshakeStartMs = 0;
                return;
            }

            long now = mSystem.currentTimeMillis();
            mScreen screen = GameCanvas.currentScreen;

            if (screen == GameScr.instance)
            {
                if (!Session_ME.connected && !Session_ME.connecting)
                {
                    if (_inGameDropStartMs == 0)
                    {
                        _inGameDropStartMs = now;
                    }
                    else if (now - _inGameDropStartMs >= 3000L)
                    {
                        _inGameDropStartMs = 0;
                        Session_ME.gI().close();
                        Session_ME2.gI().close();
                        GameCanvas.endDlg();
                        ModHooks.OnDisconnected();
                        ModLoginRecovery.SwitchCleanToLoginScr();
                        ModBridge.SendLog("WARN", "Phát hiện rớt mạng âm thầm trong game — tự động đăng nhập lại.");
                    }
                    return;
                }
                _inGameDropStartMs = 0;
                MarkInGame();
                return;
            }
            _inGameDropStartMs = 0;

            if (screen == SplashScr.instance)
            {
                _waitHandshakeStartMs = 0;
                if (_splashEnterMs == 0)
                {
                    _splashEnterMs = now;
                    SetStatus("CONNECTING", "Đang kết nối máy chủ...");
                }
                if (SplashScr.nData == -1 && now - _splashEnterMs >= 12000L)
                {
                    _splashEnterMs = 0;
                    _loginInFlight = false;
                    Session_ME.gI().close();
                    Session_ME2.gI().close();
                    SetBackoffWait("CONNECT_TIMEOUT", "Hết thời gian kết nối máy chủ", NextBackoffMs());
                    ModBridge.SendLog("WARN", "SplashScr quá 12 giây không phản hồi — chuyển về màn hình đăng nhập");
                    ModLoginRecovery.SwitchCleanToLoginScr();
                }
                return;
            }
            _splashEnterMs = 0;

            if (screen == GameCanvas.serverScreen && !ServerListScreen.loadScreen)
            {
                _waitHandshakeStartMs = 0;
                SetStatus("DOWNLOADING", "Đang tải dữ liệu game...");
                TryTriggerResourceDownload();
                if (_downloadStartMs > 0 && now - _downloadStartMs >= 25000L)
                {
                    _downloadStartMs = 0;
                    ServerListScreen.isGetData = false;
                    Session_ME.gI().close();
                    Session_ME2.gI().close();
                    SetBackoffWait("DOWNLOAD_TIMEOUT", "Hết thời gian tải dữ liệu — chờ thử lại", NextBackoffMs());
                    ModBridge.SendLog("WARN", "Tải tài nguyên -74 quá 25 giây — đóng kết nối và thử lại");
                    ModLoginRecovery.SwitchCleanToLoginScr();
                }
                return;
            }
            if (ServerListScreen.loadScreen)
            {
                _downloadStartMs = 0;
                _waitHandshakeStartMs = 0;
                if (screen == GameCanvas.serverScreen)
                {
                    if (GameCanvas.loginScr == null)
                    {
                        GameCanvas.loginScr = new LoginScr();
                    }
                    if (!string.IsNullOrEmpty(ModConfig.Username) && GameCanvas.loginScr.tfUser != null)
                    {
                        GameCanvas.loginScr.tfUser.setText(ModConfig.Username);
                    }
                    GameCanvas.loginScr.switchToMe();
                    screen = GameCanvas.currentScreen;
                }
            }

            if (screen != GameCanvas.loginScr && screen != GameCanvas.serverScreen)
            {
                _waitHandshakeStartMs = 0;
                return;
            }

            if (_nextAllowedAttemptMs > now)
            {
                _waitHandshakeStartMs = 0;
                long remSec = (_nextAllowedAttemptMs - now + 999L) / 1000L;
                if (remSec < 1L) remSec = 1L;
                SetStatus(_waitReasonCode, _waitPrefix + " (" + remSec + "s)");
                return;
            }

            if (!ModConfig.HasCredentials)
            {
                _waitHandshakeStartMs = 0;
                SetStatus("WAIT_CREDENTIALS", "Chờ thông tin đăng nhập từ QLTK...");
                return;
            }

            if (!Session_ME.connected && !Session_ME.connecting)
            {
                _waitHandshakeStartMs = 0;
                _connectStartedMs = now;
                _loginInFlight = false;
                GameCanvas.endDlg();
                ModHooks.ApplyManagedServerEndpoint();
                SetStatus("CONNECTING", "Đang kết nối máy chủ...");
                GameCanvas.connect();
                return;
            }

            if (Session_ME.connecting)
            {
                _waitHandshakeStartMs = 0;
                if (_connectStartedMs == 0) _connectStartedMs = now;
                if (now - _connectStartedMs >= 12000L)
                {
                    _connectStartedMs = 0;
                    _loginInFlight = false;
                    Session_ME.gI().close();
                    Session_ME2.gI().close();
                    GameCanvas.endDlg();
                    SetBackoffWait("CONNECT_TIMEOUT", "Kết nối bị treo — đang thử lại", NextBackoffMs());
                    ModBridge.SendLog("WARN", "TCP connecting quá 12 giây — đóng socket và kết nối lại.");
                    return;
                }
                SetStatus("CONNECTING", "Đang kết nối máy chủ...");
                return;
            }
            _connectStartedMs = 0;

            if (!IsLoginReady())
            {
                if (_waitHandshakeStartMs == 0) _waitHandshakeStartMs = now;
                if (now - _waitHandshakeStartMs >= 12000L)
                {
                    _waitHandshakeStartMs = 0;
                    _loginInFlight = false;
                    Session_ME.gI().close();
                    Session_ME2.gI().close();
                    GameCanvas.endDlg();
                    SetBackoffWait("HANDSHAKE_TIMEOUT", "Bắt tay máy chủ quá lâu — thử lại", NextBackoffMs());
                    return;
                }
                SetStatus("WAIT_HANDSHAKE", "Đang bắt tay máy chủ...");
                return;
            }

            if (!ServerListScreen.loadScreen)
            {
                if (_waitHandshakeStartMs == 0)
                {
                    _waitHandshakeStartMs = now;
                }
                if (now - _waitHandshakeStartMs >= 15000L)
                {
                    _waitHandshakeStartMs = 0;
                    _loginInFlight = false;
                    Session_ME.gI().close();
                    Session_ME2.gI().close();
                    GameCanvas.endDlg();
                    SetBackoffWait("HANDSHAKE_TIMEOUT", "Quá thời gian kiểm tra dữ liệu — chờ thử lại", NextBackoffMs());
                    ModBridge.SendLog("WARN", "Chờ gói dữ liệu -74 quá 15 giây — ngắt kết nối và thử lại");
                    return;
                }
                SetStatus("WAIT_HANDSHAKE", "Đang kiểm tra dữ liệu game...");
                return;
            }
            _waitHandshakeStartMs = 0;

            if (_loginInFlight)
            {
                if (now - _loginSentAtMs < 10000L)
                {
                    SetStatus("LOGGING_IN", "Đang đăng nhập...");
                    return;
                }
                _loginInFlight = false;
                Session_ME.gI().close();
                Session_ME2.gI().close();
                GameCanvas.endDlg();
                SetBackoffWait("LOGIN_TIMEOUT", "Quá thời gian đăng nhập — thử lại", NextBackoffMs());
                ModBridge.SendLog("WARN", "Đăng nhập quá 10 giây không phản hồi — ngắt socket và đăng nhập lại.");
                return;
            }

            GameCanvas.endDlg();
            SendManagedLogin(now);
        }

        private static void TryTriggerResourceDownload()
        {
            if (ServerListScreen.loadScreen)
            {
                _downloadStartMs = 0;
                return;
            }
            if (GameCanvas.serverScreen == null || !Session_ME.gI().IsReadyForLogin())
            {
                return;
            }
            if (!ServerListScreen.isGetData)
            {
                _downloadStartMs = mSystem.currentTimeMillis();
                GameCanvas.serverScreen.perform(2, null);
            }
            else if (_downloadStartMs == 0)
            {
                _downloadStartMs = mSystem.currentTimeMillis();
            }
        }

        private static void SendManagedLogin(long now)
        {
            string user = ModConfig.Username;
            string pass = ModConfig.GetPassword();
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
            {
                SetStatus("WAIT_CREDENTIALS", "Chờ thông tin đăng nhập từ QLTK...");
                return;
            }

            _loginInFlight = true;
            _loginSentAtMs = now;
            SetStatus("LOGGING_IN", "Đang đăng nhập...");

            if (GameCanvas.loginScr == null)
            {
                GameCanvas.loginScr = new LoginScr();
            }
            GameCanvas.loginScr.isLogin2 = false;
            Service.gI().login(user, pass, GameMidlet.VERSION, 0);
        }

        private static void ApplyBackoffFailure(bool fromSplash)
        {
            if (_fatalHalted) return;

            long now = mSystem.currentTimeMillis();
            if (_nextAllowedAttemptMs > now + 1500L)
            {
                return;
            }

            if (!string.IsNullOrEmpty(ModProxy.LastErrorText))
            {
                SetBackoffWait("PROXY_ERROR", ModProxy.LastErrorText, NextBackoffMs());
                return;
            }

            string reason = Session_ME.lastDisconnectReason ?? string.Empty;
            if (fromSplash || reason.IndexOf("Timeout", StringComparison.OrdinalIgnoreCase) >= 0 || reason.IndexOf("Hết thời gian", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                SetBackoffWait("CONNECT_TIMEOUT", "Hết thời gian kết nối máy chủ", NextBackoffMs());
                return;
            }

            SetBackoffWait("DISCONNECTED_WAIT", "Mất kết nối — chờ vào lại", NextBackoffMs());
        }

        private static void HandleServerNotice(string text)
        {
            if (!ModConfig.IsManaged || _fatalHalted || string.IsNullOrEmpty(text))
            {
                return;
            }

            NoticeClassification cls = ModLoginRecovery.ClassifyNotice(text);
            if (cls.Action == NoticeActionKind.CaptchaPause)
            {
                _fatalHalted = true;
                _loginInFlight = false;
                SetStatus(cls.StatusCode, cls.StatusPrefix);
                ModBridge.SendLog("WARN", "Phát hiện CAPTCHA khi đăng nhập: " + text);
                ModBridge.TickTelemetry();
                return;
            }

            if (cls.Action == NoticeActionKind.FatalAuth)
            {
                _fatalHalted = true;
                _loginInFlight = false;
                SetStatus(cls.StatusCode, cls.StatusPrefix);
                ModBridge.SendLog("ERROR", "Dừng tự đăng nhập do lỗi tài khoản: " + text);
                return;
            }

            if (cls.Action == NoticeActionKind.RetryBackoff)
            {
                _loginInFlight = false;
                if (string.Equals(cls.StatusCode, "MAINTENANCE_WAIT", StringComparison.Ordinal))
                {
                    ModBridge.SendServerMaint(text);
                }
                if (cls.ForceCloseSession)
                {
                    ModLoginRecovery.CloseSessionsAndDismissDlg();
                    if (GameCanvas.currentScreen != GameCanvas.loginScr)
                    {
                        ModLoginRecovery.SwitchCleanToLoginScr();
                    }
                }
                SetBackoffWait(cls.StatusCode, cls.StatusPrefix, cls.DelayMs > 0 ? cls.DelayMs : NextBackoffMs());
                ModBridge.SendLog("WARN", cls.StatusPrefix + " (" + text + ")");
                return;
            }

            PowerDropSafety.CheckMaintenanceNotice(text, mSystem.currentTimeMillis());
        }

        private static long NextBackoffMs()
        {
            int idx = _backoffIndex;
            if (idx >= BackoffStepsMs.Length) idx = BackoffStepsMs.Length - 1;
            else _backoffIndex++;
            return BackoffStepsMs[idx];
        }

        private static void SetBackoffWait(string code, string prefix, long delayMs)
        {
            long now = mSystem.currentTimeMillis();
            _nextAllowedAttemptMs = now + delayMs;
            _waitReasonCode = code;
            _waitPrefix = prefix;
            long sec = (delayMs + 999L) / 1000L;
            SetStatus(code, prefix + " (" + sec + "s)");
        }

        private static void SetStatus(string code, string text)
        {
            _statusCode = code ?? "INIT";
            _statusText = text ?? string.Empty;
        }
    }
}

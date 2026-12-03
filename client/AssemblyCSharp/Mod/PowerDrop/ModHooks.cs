using System;
using System.Net.Sockets;
using UnityEngine;

namespace AutoGiamSM.ClientMod
{
    public static partial class ModHooks
    {
        private static IPowerDropAutomation _automation = new NullPowerDropAutomation();

        public static string LastConnectedIp = string.Empty;

        public static bool IsManagedMode
        {
            get { return ModConfig.IsManaged; }
        }

        public static bool HasLoggedInOnce
        {
            get { return ModLogin.HasLoggedInOnce; }
        }

        public static IPowerDropAutomation Automation
        {
            get { return _automation; }
        }

        public static void RegisterAutomation(IPowerDropAutomation automation)
        {
            _automation = automation ?? new NullPowerDropAutomation();
        }

        static partial void InitializeAutomationModule();

        public static void Initialize()
        {
            ModConfig.ParseCommandLine();
            ModLogin.Initialize();
            InitializeAutomationModule();
            ModBridge.Start();
        }

        public static bool ApplyWindowResolution()
        {
            if (!ModConfig.IsManaged)
            {
                return false;
            }
            Screen.SetResolution(ModConfig.WindowWidth, ModConfig.WindowHeight, false);
            return true;
        }

        public static int GetWindowWidth()
        {
            return ModConfig.IsManaged ? ModConfig.WindowWidth : Screen.width;
        }

        public static int GetWindowHeight()
        {
            return ModConfig.IsManaged ? ModConfig.WindowHeight : Screen.height;
        }

        public static int GetTargetFps()
        {
            return ModConfig.IsManaged ? ModConfig.TargetFps : 60;
        }

        public static void OnMainThreadTick()
        {
            ModDispatchQueue.Drain(8);
        }

        public static void OnAppQuit()
        {
            ModDispatchQueue.Clear();
            ModBridge.Stop();
        }

        public static void OnGlobalUpdate()
        {
            ModConfig.ApplyGameSpeed();
            ModConfig.SyncCanvasResolutionIfChanged();
            WindowTitleHelper.TickEnsureTitle();
            ModLogin.TickGlobal();
            ModBridge.TickTelemetry();
        }

        public static void OnSplashUpdate()
        {
            ModLogin.OnSplashUpdate();
        }

        public static void ApplyManagedServerEndpoint()
        {
            if (!ModConfig.IsManaged)
            {
                return;
            }

            string host;
            int port;
            string name;
            int resolvedIndex;
            ServerEndpointTable.Resolve(
                ModConfig.ServerIndex,
                ModConfig.Host,
                ModConfig.Port,
                ModConfig.ServerName,
                out host,
                out port,
                out name,
                out resolvedIndex);

            if (ServerListScreen.nameServer != null &&
                resolvedIndex >= 0 &&
                resolvedIndex < ServerListScreen.nameServer.Length)
            {
                ServerListScreen.ipSelect = resolvedIndex;
            }
            else
            {
                ServerListScreen.ipSelect = 0;
            }

            GameMidlet.IP = host;
            GameMidlet.PORT = port;
            LoginScr.serverName = name;
            mResources.loadLanguague(0);
        }

        public static void OnServerListLoaded()
        {
            ModLogin.OnServerListLoaded();
        }

        public static void OnServerListUpdate()
        {
            ModLogin.OnServerListUpdate();
        }

        public static void OnDownloadDataShow()
        {
            ModLogin.OnDownloadDataShow();
        }

        public static void OnLoginScrUpdate()
        {
            // Global login/connect tick runs via OnGlobalUpdate()
        }

        public static void RequestAutoLogin()
        {
            ModLogin.RequestAutoLogin();
        }

        public static void ScheduleRelogin(long delayMs)
        {
            ModLogin.ScheduleRelogin(delayMs);
        }

        public static bool IsLoginReady()
        {
            return ModLogin.IsLoginReady();
        }

        public static void OnSessionConnecting(ref string host, ref int port)
        {
            if (!ModConfig.IsManaged)
            {
                return;
            }
            string resolvedHost;
            int resolvedPort;
            string name;
            int idx;
            if (ServerEndpointTable.Resolve(
                ModConfig.ServerIndex,
                ModConfig.Host,
                ModConfig.Port,
                ModConfig.ServerName,
                out resolvedHost,
                out resolvedPort,
                out name,
                out idx))
            {
                host = resolvedHost;
                port = resolvedPort;
            }
        }

        public static TcpClient ConnectSocket(string host, int port)
        {
            return ModProxy.Connect(host, port);
        }

        public static void OnMainSessionConnected()
        {
            ModLogin.OnMainSessionConnected();
        }

        public static void OnDisconnected()
        {
            ModLogin.OnDisconnected();
            _automation.OnDisconnected();
        }

        public static void OnConnectionFail(bool fromSplash)
        {
            ModLogin.OnConnectionFail(fromSplash);
            _automation.OnDisconnected();
        }

        public static void OnNetworkDiag(string info)
        {
            if (!string.IsNullOrEmpty(info))
            {
                ModBridge.SendLog("NET", info);
            }
        }

        public static void OnBeforeLogin(ref string username, ref string pass, ref sbyte type)
        {
            if (ModConfig.IsManaged && ModConfig.HasCredentials)
            {
                username = ModConfig.Username;
                pass = ModConfig.GetPassword();
                type = 0;
            }
        }

        public static void OnDialogMessage(string info)
        {
            ModLogin.OnDialogMessage(info);
        }

        public static void OnServerMessage(string text)
        {
            ModLogin.OnServerMessage(text);
            _automation.OnSystemMessage(text);
        }

        public static void OnInfoMessage(string text)
        {
            _automation.OnSystemMessage(text);
        }

        public static bool ShouldBlockRmsKey(string filename, bool isWrite)
        {
            if (!ModConfig.IsManaged || string.IsNullOrEmpty(filename))
            {
                return false;
            }
            if (string.Equals(filename, "acc", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filename, "pass", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filename, "svselect", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (isWrite && string.Equals(filename, "NRIPlink", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        public static void OnGameUpdate()
        {
            ModLogin.MarkInGame();
            _automation.OnGameUpdate();
        }

        public static void OnGamePaint(mGraphics g)
        {
            ModHud.Paint(g);
        }

        public static void OnServerCaptchaImage(sbyte[] data, int length, string strCapcha)
        {
            AutoCaptcha.OnServerCaptchaImage(data, length, strCapcha);
        }

        public static void OnServerCaptchaSolved()
        {
            AutoCaptcha.OnServerCaptchaSolved();
        }

        public static bool ShouldSkipFullPaint()
        {
            return ModConfig.IsManaged && ModConfig.BlackScreen && !AutoCaptcha.IsActive;
        }

        public static bool ShouldReduceGfx()
        {
            return ModConfig.IsManaged && (ModConfig.ReduceGfx || ModConfig.BlackScreen);
        }

        public static void PaintBlackScreenOverlay(mGraphics g)
        {
            if (g == null) return;
            g.setColor(0x0B0F17);
            g.fillRect(0, 0, GameCanvas.w, GameCanvas.h);
            ModHud.Paint(g);
        }

        public static void OnHotKey()
        {
        }

        public static bool OnChatCommand(string text)
        {
            return _automation.OnChatCommand(text);
        }

        public static void OnMapLoaded()
        {
            _automation.OnMapLoaded();
        }

        public static void OnMapTransReceived()
        {
            _automation.OnMapTransReceived();
        }

        public static void OnZoneDataReceived()
        {
            _automation.OnZoneDataReceived();
        }

        public static bool OnFriendListReceived()
        {
            return _automation.OnFriendListReceived();
        }

        public static void OnPlayerDied(long newPower)
        {
            _automation.OnPlayerDied(newPower);
        }

        public static void OnPowerChanged(long newPower)
        {
            _automation.OnPowerChanged(newPower);
        }

        public static void OnAttackedByPlayer(int attackerCharId)
        {
            _automation.OnAttackedByPlayer(attackerCharId);
        }

        public static bool OnTransportShow()
        {
            return _automation.OnTransportShow();
        }

        public static bool OnTeleportDepart(sbyte kind)
        {
            return _automation.OnTeleportDepart(kind);
        }

        public static bool OnTeleportArrive(sbyte teleportType)
        {
            return _automation.OnTeleportArrive(teleportType);
        }

        public static bool TrySkipTeleportPod(Teleport tp)
        {
            return _automation.TrySkipTeleportPod(tp);
        }
    }
}
